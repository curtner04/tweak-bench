using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace TweakBench.Tools
{
    /// <summary>One problem found in the logs, explained: what happened, the likely cause, what to do, and the events behind it.</summary>
    public sealed class Incident
    {
        /// <summary>
        /// "stuck-restart", "slow-restart", "crash", "freeze", "power-loss", "thermal", "graphics", "hardware", "disk", "app", "service",
        /// "update-failed", "update-check", "update-restart", "memory", "memory-test", "dump", "other".
        /// </summary>
        public string Kind = "";
        public Importance Importance;
        public string Topic = EventKnowledge.TopicWindows;
        /// <summary>When it happened (the first time, for repeated problems).</summary>
        public DateTime Time;
        /// <summary>The last time, for repeated problems.</summary>
        public DateTime? LastTime;
        /// <summary>How many times it happened (events, or bursts for crashing apps and services).</summary>
        public int Count = 1;
        public string Title = "";
        /// <summary>A one-sentence answer for the "In short" line, or null to use the title.</summary>
        public string Headline;
        public string WhatHappened = "";
        public string LikelyCause = "";
        public List<string> Steps = new List<string>();
        /// <summary>The events behind it, at most 50 (the newest).</summary>
        public List<LogEvent> Evidence = new List<LogEvent>();
        /// <summary>How many events are behind it in total (Evidence may hold fewer).</summary>
        public int EventTotal;
        /// <summary>A stop code, for blue screens.</summary>
        public StopCode Stop;
        /// <summary>A crash dump file the events name (it may have been removed since).</summary>
        public string DumpFile;
    }

    /// <summary>One start of Windows, and how the run before it ended.</summary>
    public sealed class StartRecord
    {
        public DateTime Started;
        /// <summary>When the run before ended (clean stop, or the last time Windows was seen working), when known.</summary>
        public DateTime? PreviousEnd;
        /// <summary>"restart", "shutdown", "crash", "freeze", "power-button", "unknown".</summary>
        public string How = "unknown";
        /// <summary>A plain sentence: "Restarted normally, asked by Windows Update. Back 2 minutes later."</summary>
        public string Description = "";
        public Importance Importance = Importance.ForYourInformation;
        public Incident Incident;
        /// <summary>Windows' start-up number from Kernel-Boot event 20 (LastBootId), when logged.</summary>
        public long? BootId;
        /// <summary>How long the PC's firmware (BIOS/UEFI) took before Windows, from Kernel-Boot event 30, in seconds (0 = unknown).</summary>
        public double FirmwareSeconds;
        public TimeSpan? Gap { get { return PreviousEnd.HasValue ? Started - PreviousEnd.Value : (TimeSpan?)null; } }
    }

    public sealed class EventAnalysis
    {
        public DateTime From, To;
        /// <summary>Most important first, then the topics that explain hangs and crashes, then newest first.</summary>
        public List<Incident> Incidents = new List<Incident>();
        /// <summary>Newest first.</summary>
        public List<StartRecord> Starts = new List<StartRecord>();
        public int EventCount, ErrorCount, WarningCount, HarmlessCount;
        public string Headline = "";
        public Importance HeadlineImportance = Importance.ForYourInformation;
        /// <summary>The usual length of the PC's own start-up (median of Kernel-Boot 30), in seconds, or 0.</summary>
        public double UsualFirmwareSeconds;
        public PcFacts Facts;

        public int CountOf(Importance i) { return Incidents.Count(x => x.Importance == i); }
    }

    /// <summary>
    /// Turns raw System and Application events into a short list of what matters: crashes, freezes, restarts that did not come back,
    /// hardware, graphics and disk errors, crashing apps and services, failed updates. Pure (no Windows calls), so it is unit-tested.
    /// </summary>
    public static class EventAnalyzer
    {
        /// <summary>Restart gaps (Windows closing to Windows starting): slow, stuck, serious. A restart normally takes a few minutes.</summary>
        public static readonly TimeSpan SlowRestart = TimeSpan.FromMinutes(4), StuckRestart = TimeSpan.FromMinutes(10), SeriousStuckRestart = TimeSpan.FromMinutes(30);
        /// <summary>Windows Update restarts can include long install steps (feature updates), so they get longer limits.</summary>
        public static readonly TimeSpan SlowUpdateRestart = TimeSpan.FromMinutes(20), StuckUpdateRestart = TimeSpan.FromMinutes(60), SeriousUpdateRestart = TimeSpan.FromMinutes(120);
        /// <summary>Crashes of one app within this time are one burst.</summary>
        public static readonly TimeSpan Burst = TimeSpan.FromMinutes(10);
        /// <summary>Another problem this close in time is mentioned as possibly related.</summary>
        public static readonly TimeSpan RelatedWindow = TimeSpan.FromDays(7);

        static bool IsStart(LogEvent e) { return e.Is(EventKnowledge.KernelGeneral, 12); }
        static bool IsStop(LogEvent e) { return e.Is(EventKnowledge.KernelGeneral, 13) || e.Is("EventLog", 6006); }
        static bool IsBootReport(LogEvent e) { return e.Is(EventKnowledge.KernelPower, 41) || e.Is("EventLog", 6008) || e.Is(EventKnowledge.BugCheckProvider, 1001); }
        static bool IsBootStatus(LogEvent e) { return e.Is(EventKnowledge.KernelBoot, 20); }
        static bool IsFirmwareTime(LogEvent e) { return e.Is(EventKnowledge.KernelBoot, 30); }

        public static EventAnalysis Analyze(IEnumerable<LogEvent> source, DateTime from, DateTime to, PcFacts facts = null)
        {
            var a = new EventAnalysis { From = from, To = to, Facts = facts };
            List<LogEvent> events = source.Where(e => e != null).GroupBy(e => e.Key).Select(g => g.First())
                .OrderBy(e => e.Time).ThenBy(e => e.Log, StringComparer.Ordinal).ThenBy(e => e.RecordId).ToList();
            a.EventCount = events.Count;
            a.ErrorCount = events.Count(e => e.IsError);
            a.WarningCount = events.Count(e => e.IsWarning);
            a.HarmlessCount = events.Count(e => (e.IsError || e.IsWarning) && EventKnowledge.Explain(e).Importance == Importance.UsuallyHarmless);
            var firmware = events.Where(IsFirmwareTime).Select(EventKnowledge.FirmwareSeconds).Where(s => s > 0).OrderBy(s => s).ToList();
            if (firmware.Count > 0) a.UsualFirmwareSeconds = firmware[firmware.Count / 2];

            var used = new HashSet<string>();
            Starts(a, events, used);
            Grouped(a, events, used);
            Related(a);

            a.Incidents = a.Incidents.OrderBy(i => i.Importance).ThenBy(i => TopicRank(i.Topic)).ThenByDescending(i => i.LastTime ?? i.Time).ToList();
            a.Starts = a.Starts.OrderByDescending(s => s.Started).ToList();
            foreach (var i in a.Incidents) if (i.EventTotal < i.Evidence.Count) i.EventTotal = i.Evidence.Count;
            Headline(a);
            return a;
        }

        /// <summary>Within one importance level, topics that explain hangs and crashes come first.</summary>
        public static int TopicRank(string topic)
        {
            switch (topic)
            {
                case EventKnowledge.TopicCrashes: return 0;
                case EventKnowledge.TopicHardware: return 1;
                case EventKnowledge.TopicMemory: return 2;
                case EventKnowledge.TopicGraphics: return 3;
                case EventKnowledge.TopicDisks: return 4;
                case EventKnowledge.TopicSleep: return 5;
                case EventKnowledge.TopicWindows: return 6;
                case EventKnowledge.TopicApps: return 7;
                case EventKnowledge.TopicServices: return 8;
                case EventKnowledge.TopicUpdates: return 9;
                default: return 10;
            }
        }

        // ------------------------------------------------------------------ starts, shutdowns and crashes

        sealed class StartContext
        {
            public LogEvent Start, Status, Firmware, ClockJump;
            public List<LogEvent> After;
            public TimeSpan Jump;
        }

        static void Starts(EventAnalysis a, List<LogEvent> events, HashSet<string> used)
        {
            LogEvent lastStop = null, lastRequest = null, lastAction = null, lastAlive = null;
            long? previousBootId = null;
            for (int i = 0; i < events.Count; i++)
            {
                LogEvent e = events[i];
                if (IsStart(e))
                {
                    var ctx = Context(events, i);
                    var start = new StartRecord { Started = e.Time };
                    if (ctx.Status != null)
                    {
                        ulong id = EventKnowledge.Num(ctx.Status.Get("LastBootId"));
                        if (id > 0) start.BootId = (long)id;
                    }
                    if (ctx.Firmware != null) start.FirmwareSeconds = EventKnowledge.FirmwareSeconds(ctx.Firmware);
                    // Reports about the previous run are written a few seconds to a few minutes after the start.
                    var reports = ctx.After.Where(IsBootReport).ToList();
                    LogEvent k41 = reports.FirstOrDefault(x => x.Is(EventKnowledge.KernelPower, 41));
                    LogEvent e6008 = reports.FirstOrDefault(x => x.Is("EventLog", 6008));
                    LogEvent bug = reports.FirstOrDefault(x => x.Is(EventKnowledge.BugCheckProvider, 1001));
                    if (k41 != null || e6008 != null || bug != null)
                        Unexpected(a, events, start, ctx, k41, e6008, bug, lastAlive, used);
                    else if (lastStop != null)
                        Clean(a, events, i, start, ctx, lastStop, lastRequest, lastAction, previousBootId, used);
                    else
                    {
                        start.How = "unknown";
                        start.Description = lastAlive == null ? "Not known (that was before the time range)." : "Not recorded.";
                    }
                    a.Starts.Add(start);
                    previousBootId = start.BootId;
                    lastStop = lastRequest = lastAction = null;
                    lastAlive = e;
                    continue;
                }
                if (IsBootReport(e) || IsBootStatus(e) || IsFirmwareTime(e)) continue;
                if (IsStop(e)) { if (lastStop == null || e.Is(EventKnowledge.KernelGeneral, 13)) lastStop = e; }
                else if (e.Is("User32", 1074)) lastRequest = e;
                else if (e.Is(EventKnowledge.KernelPower, 109)) lastAction = e;
                lastAlive = e;
            }
        }

        /// <summary>The start-up records written with a start (they carry the start's own time) and the events of its first minutes.</summary>
        static StartContext Context(List<LogEvent> events, int i)
        {
            LogEvent e = events[i];
            var ctx = new StartContext { Start = e };
            ctx.After = events.Skip(i + 1).TakeWhile(x => x.Time <= e.Time.AddMinutes(10) && !IsStart(x)).ToList();
            var near = events.Take(i).Reverse().TakeWhile(x => x.Time >= e.Time.AddSeconds(-5)).Concat(ctx.After.Where(x => x.Time <= e.Time.AddSeconds(60))).ToList();
            ctx.Status = near.Where(IsBootStatus).OrderBy(x => Math.Abs((x.Time - e.Time).TotalSeconds)).FirstOrDefault();
            ctx.Firmware = near.Where(IsFirmwareTime).OrderBy(x => Math.Abs((x.Time - e.Time).TotalSeconds)).FirstOrDefault();
            foreach (var c in ctx.After.Where(x => x.Is(EventKnowledge.KernelGeneral, 1) && x.Time <= e.Time.AddMinutes(5)))
            {
                DateTime n, o;
                if (DateTime.TryParse(c.Get("NewTime"), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out n)
                    && DateTime.TryParse(c.Get("OldTime"), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out o)
                    && Math.Abs((n - o).TotalMinutes) >= 2 && Math.Abs((n - o).TotalMinutes) > Math.Abs(ctx.Jump.TotalMinutes))
                {
                    ctx.ClockJump = c;
                    ctx.Jump = n - o;
                }
            }
            return ctx;
        }

        static bool WasRestart(LogEvent request, LogEvent action)
        {
            if (action != null)
            {
                // POWER_ACTION: 4 = PowerActionShutdown, 5 = PowerActionShutdownReset (restart), 6 = PowerActionShutdownOff.
                ulong type = EventKnowledge.Num(action.Get("ShutdownActionType"));
                if (type == 5) return true;
                if (type == 4 || type == 6) return false;
                if ((action.Message ?? "").IndexOf("Reboot", StringComparison.OrdinalIgnoreCase) >= 0) return true;
            }
            if (request != null)
            {
                string type = request.Get("param5");
                if (!string.IsNullOrEmpty(type)) return EventKnowledge.IsRestartType(type);
                return (request.Message ?? "").IndexOf("Shutdown Type: restart", StringComparison.OrdinalIgnoreCase) >= 0;
            }
            return false;
        }

        static string Who(LogEvent request) { return request == null ? null : EventKnowledge.Requester(request.Get("param1")); }

        static bool IsMajorUpdate(string name)
        {
            return name.IndexOf("KB", StringComparison.Ordinal) >= 0 && name.IndexOf("Security Intelligence", StringComparison.OrdinalIgnoreCase) < 0
                && name.IndexOf("Defender", StringComparison.OrdinalIgnoreCase) < 0 && name.IndexOf("Malicious Software Removal", StringComparison.OrdinalIgnoreCase) < 0;
        }

        static void Clean(EventAnalysis a, List<LogEvent> events, int index, StartRecord start, StartContext ctx, LogEvent stop, LogEvent request, LogEvent action, long? previousBootId, HashSet<string> used)
        {
            LogEvent e = ctx.Start;
            bool restart = WasRestart(request, action);
            string who = Who(request);
            bool byUpdate = who != null && who.StartsWith("Windows Update", StringComparison.Ordinal);
            // A Windows upgrade started from Setup (an ISO or the Media Creation Tool) installs between closing and starting, often for an hour.
            bool upgrade = !byUpdate && request != null && Regex.IsMatch(request.Get("param3") ?? "", "Upgrade|Service Pack", RegexOptions.IgnoreCase);
            bool longInstall = byUpdate || upgrade;
            start.PreviousEnd = stop.Time;
            start.How = restart ? "restart" : "shutdown";
            TimeSpan gap = start.Gap.Value;
            start.Description = (restart ? "Restarted normally" : "Shut down normally") + (who != null ? ", asked by " + who : "") + ". "
                + (restart ? "Back " + Duration(gap) + " later." : "Off for " + Duration(gap) + ".");
            TimeSpan slow = longInstall ? SlowUpdateRestart : SlowRestart, stuckAt = longInstall ? StuckUpdateRestart : StuckRestart, serious = longInstall ? SeriousUpdateRestart : SeriousStuckRestart;
            if (!restart || gap < slow) return;

            bool stuck = gap >= stuckAt;
            var inc = new Incident
            {
                Kind = stuck ? "stuck-restart" : "slow-restart",
                Importance = gap >= serious ? Importance.Serious : stuck ? Importance.WorthALook : Importance.ForYourInformation,
                Topic = EventKnowledge.TopicCrashes,
                Time = stop.Time,
                LastTime = start.Started,
                Title = stuck ? "The PC did not come back after a restart" : "A restart took longer than usual",
            };
            var evidence = new List<LogEvent> { request, action, stop, e, ctx.Status, ctx.Firmware };

            // What came right after: a second Windows Update restart, and the update Windows reported installed.
            LogEvent again = events.Skip(index + 1).TakeWhile(x => x.Time <= e.Time.AddMinutes(15)).FirstOrDefault(EventKnowledge.IsUpdateRestart);
            LogEvent installed = events.Skip(index + 1).TakeWhile(x => x.Time <= e.Time.AddMinutes(60))
                .FirstOrDefault(x => x.Is(EventKnowledge.WindowsUpdate, 19) && IsMajorUpdate(EventKnowledge.UpdateName(x)));
            if (again != null) evidence.Add(again);
            if (installed != null) evidence.Add(installed);

            var what = new StringBuilder();
            what.Append("At " + When(stop.Time) + " Windows closed normally to restart" + (who != null ? ", because " + who + " asked for it" : "") + ". ");
            what.Append("Windows did not start again until " + When(start.Started, stop.Time) + ", " + Duration(gap) + " later" + (longInstall && !stuck ? "" : longInstall ? "; even an update or upgrade restart rarely takes that long" : "; a restart normally takes a few minutes") + ".");
            bool bootFailed = ctx.Status != null && string.Equals(ctx.Status.Get("LastBootGood"), "false", StringComparison.OrdinalIgnoreCase);
            long? attempts = start.BootId.HasValue && previousBootId.HasValue ? start.BootId.Value - previousBootId.Value - 1 : (long?)null;
            if (stuck)
            {
                what.Append(" Windows logged no error");
                if (bootFailed) what.Append(", and its start-up check says an attempt to start Windows did not finish.");
                else if (attempts == 0) what.Append(", and it has no record of starting in between.");
                else if (attempts > 0) what.Append(", and its start-up numbers show " + Times((int)attempts.Value, "attempt", "attempts") + " to start in between that got nowhere.");
                else what.Append(".");
            }
            if (start.FirmwareSeconds > 0)
            {
                bool usual = a.UsualFirmwareSeconds > 0 && start.FirmwareSeconds <= a.UsualFirmwareSeconds * 1.5 + 30;
                what.Append(" When it did start, the PC's own start-up before Windows took " + Approx(start.FirmwareSeconds)
                    + (a.UsualFirmwareSeconds > 0 ? (usual ? ", as usual for this PC" : ", much longer than its usual " + Approx(a.UsualFirmwareSeconds)) : "")
                    + (stuck && usual ? ", so it was not simply a very slow start: something held it until the PC was reset (for example by holding the power button). That timing only covers this start, not where the PC was stuck before it." : "."));
            }
            if (ctx.ClockJump != null)
            {
                what.Append(" At start-up the PC's clock was " + (ctx.Jump > TimeSpan.Zero ? "set forward" : "set back") + " by " + Duration(ctx.Jump.Duration()) + ", which often means the BIOS/UEFI reset its settings or its clock battery is weak.");
                evidence.Add(ctx.ClockJump);
            }
            if (again != null) what.Append(" " + (again.Time - e.Time < TimeSpan.FromMinutes(2) ? "A minute" : Duration(again.Time - e.Time)) + " after it came back, Windows Update restarted it again to finish installing updates.");
            if (installed != null) what.Append(" Windows then reported " + EventKnowledge.UpdateName(installed) + " as installed (" + When(installed.Time, e.Time) + ").");
            inc.WhatHappened = what.ToString();

            string bios = a.Facts != null ? a.Facts.BiosLine(start.Started) : null;
            string memory = a.Facts != null ? a.Facts.MemoryLine() : null;
            if (stuck && bootFailed)
            {
                inc.LikelyCause = "Windows shut down cleanly, then got stuck while starting again: the PC reached Windows' own start-up, but it never completed. "
                    + "That is often Windows finishing updates (\"Working on updates\"), a driver that hangs while loading, or the drive Windows is on. Windows cannot write to its logs that early, which is why there is no error for it.";
                inc.Headline = "Windows closed normally at " + When(stop.Time) + " to restart, then got stuck while starting again for " + Duration(gap) + ". Windows logged no error; its start-up check shows the start did not finish.";
                inc.Steps.Add("If it happens again, note what the screen shows (a spinning circle, \"Working on updates\", a black screen with a cursor, or nothing at all).");
                inc.Steps.Add("Run \"Check system files\" and \"Repair Windows image\" on the Repair & tools page, and update the chipset, storage and graphics drivers.");
                inc.Steps.Add("Update the motherboard's BIOS/UEFI from the maker's website." + (bios != null ? " This PC has " + bios + "." : ""));
            }
            else if (stuck)
            {
                var cause = new StringBuilder();
                if (upgrade)
                    cause.Append("This restart was for a Windows upgrade. An upgrade installs between Windows closing and starting, can take an hour or more and logs nothing while it runs, so a long wait alone is not a fault. "
                        + "If the screen stayed black or frozen the whole time and you had to hold the power button, read on. ");
                cause.Append("Windows cannot see anything after its last shutdown message, so this is a best guess. ");
                cause.Append("Windows finished closing and recorded no crash" + (attempts == 0 ? ", and it has no record of starting in between" : "") + ", so the PC stalled between Windows closing and Windows starting: ");
                cause.Append("either at the hand-off from shutdown to restart (the PC never fully reset), or in its own start-up (BIOS/UEFI), which checks the memory and brings up the graphics card and the screens"
                    + (byUpdate ? ", which can include a firmware step that came with the update" : "") + ". Black screens and a PC that only responds to holding the power button fit either. ");
                cause.Append("Less likely: a device (USB or the boot drive) not answering. The first step below is how to tell them apart next time. ");
                cause.Append("(If you were in the BIOS setup or started another operating system then, this is expected.)");
                inc.LikelyCause = cause.ToString();
                inc.Headline = upgrade
                    ? "Windows closed at " + When(stop.Time) + " to install an upgrade and did not start again for " + Duration(gap) + ". Upgrades can take a long time and log nothing while they run; if the screen stayed black until you held the power button, the PC stalled."
                    : "Windows closed normally at " + When(stop.Time) + " to restart" + (byUpdate ? " for Windows Update" : "") + ", then the PC did not come back for " + Duration(gap)
                    + ". Windows logged no error; the PC most likely stalled between Windows closing and Windows starting (at the restart itself or in its BIOS/UEFI start-up).";
                inc.Steps.Add("If it happens again, before you turn the PC off: look at the motherboard's status lights or two-digit code display (if it has one), check whether the fans spin, and press Num Lock to see whether its light changes. That shows where it is stuck.");
                if (byUpdate) inc.Steps.Add("Windows Update chose the time of this restart. " + UpdateRestartAdvice(a.Facts));
                inc.Steps.Add("Update the motherboard's BIOS/UEFI from the maker's website." + (bios != null ? " This PC has " + bios + "." : "") + " Hangs while restarting are a common thing BIOS updates fix, especially on new platforms and with a lot of memory.");
                inc.Steps.Add(a.Facts != null && a.Facts.MemoryAboveStandard
                    ? "This PC's memory is " + memory + ", so a speed profile (EXPO or XMP) or an overclock is on. A restart is where an almost-stable memory setting shows: try the profile off (or a lower speed) for a while."
                    : "If the memory runs with an XMP or EXPO speed profile, or the processor is overclocked or undervolted, a restart is where an almost-stable setting shows. Try the profile off (or a lower speed) for a while.");
                inc.Steps.Add("Unplug USB devices you do not need (hubs, capture cards, docks, external drives) and see whether restarts work reliably.");
            }
            else
            {
                inc.LikelyCause = byUpdate
                    ? "Windows Update restarts can take longer while updates finish installing, and the PC's own start-up (BIOS/UEFI) adds its time."
                    : upgrade ? "A Windows upgrade installs during the restart, which takes a while; the PC's own start-up (BIOS/UEFI) adds its time."
                    : "The time between Windows closing and starting again is the PC's own start-up (BIOS/UEFI). It is longer after memory or BIOS changes, while the PC re-checks its memory, or when a device is slow to answer.";
                inc.Steps.Add("Nothing to do if it happens once. If every restart is slow, update the BIOS/UEFI and check its fast boot and memory settings.");
            }
            inc.Evidence.AddRange(evidence.Where(x => x != null).Distinct());
            foreach (var x in inc.Evidence) used.Add(x.Key);
            if (stuck) start.Description = "Closed normally to restart" + (who != null ? ", asked by " + who : "") + ", then took " + Duration(gap) + " to come back.";
            start.Incident = inc;
            start.Importance = inc.Importance;
            a.Incidents.Add(inc);
        }

        static void Unexpected(EventAnalysis a, List<LogEvent> events, StartRecord start, StartContext ctx, LogEvent k41, LogEvent e6008, LogEvent bug, LogEvent lastAlive, HashSet<string> used)
        {
            LogEvent e = ctx != null ? ctx.Start : null;
            StopCode stop = (bug != null ? EventKnowledge.StopCodeOf(bug) : null) ?? (k41 != null ? EventKnowledge.StopCodeOf(k41) : null);
            DateTime? lastSign = Parse6008(e6008);
            bool fromLastEvent = false;
            if (!lastSign.HasValue && lastAlive != null) { lastSign = lastAlive.Time; fromLastEvent = true; }
            if (lastSign.HasValue && lastSign.Value > start.Started) { lastSign = null; fromLastEvent = false; }
            start.PreviousEnd = lastSign;

            DateTime? powerButton = null;
            bool longPress = false, sleep = false;
            if (k41 != null)
            {
                ulong ft = EventKnowledge.Num(k41.Get("PowerButtonTimestamp"));
                if (ft != 0) { try { powerButton = DateTime.FromFileTimeUtc((long)ft).ToLocalTime(); } catch (ArgumentException) { } }
                longPress = string.Equals(k41.Get("LongPowerButtonPressDetected"), "true", StringComparison.OrdinalIgnoreCase);
                sleep = EventKnowledge.Num(k41.Get("SleepInProgress")) != 0 || string.Equals(k41.Get("ConnectedStandbyInProgress"), "true", StringComparison.OrdinalIgnoreCase);
                // The timestamp is the last press of the button, which can be an earlier, unrelated press.
                if (powerButton.HasValue && (powerButton.Value > start.Started.AddMinutes(1) || powerButton.Value < start.Started.AddDays(-3))) powerButton = null;
                if (powerButton.HasValue && !longPress && lastSign.HasValue && powerButton.Value < lastSign.Value.AddMinutes(-5)) powerButton = null;
            }
            bool buttonDump = stop != null && stop.Kind == "power-button";
            if (buttonDump) { longPress = true; stop = null; }

            // A fatal hardware error recorded at start-up about the previous session is the likely cause.
            LogEvent whea = ctx == null ? null : ctx.After.FirstOrDefault(x => EventKnowledge.IsFatalWhea(x) && (EventKnowledge.IsBootRecord(x) || x.Time <= start.Started.AddMinutes(2)));

            var inc = new Incident { Importance = Importance.Serious, Topic = EventKnowledge.TopicCrashes, Time = lastSign ?? start.Started, LastTime = start.Started, Stop = stop };
            string lastLine = lastSign.HasValue ? (fromLastEvent ? "The last thing Windows logged before it stopped was at " : "Windows was last seen working at ") + When(lastSign.Value) + ". " : "";
            string backLine = "It started again at " + When(start.Started, lastSign) + (start.Gap.HasValue && start.Gap.Value >= TimeSpan.FromMinutes(1) ? " (" + Duration(start.Gap.Value) + " later)" : "") + ".";
            string sleepLine = sleep ? " It happened while the PC was going to sleep or waking up, which points at a driver's sleep support or the BIOS." : "";
            string wheaLine = whea != null ? " At start-up the hardware reported a fatal error from the session before (" + EventKnowledge.Explain(whea).Title.ToLowerInvariant() + "), the likely cause." : "";
            string when = When(lastSign ?? start.Started);
            if (stop != null)
            {
                inc.Kind = "crash";
                start.How = "crash";
                inc.Title = "Blue screen crash: " + stop.Name;
                // The time from the last sign of life to the start includes the PC's own restart, so no "N minutes later" here.
                string crashBack = "It was running again at " + When(start.Started, lastSign) + ", after the PC restarted" + (lastSign.HasValue ? ", so the crash happened in between" : "") + ".";
                inc.WhatHappened = "Windows hit a problem it could not recover from, showed a blue screen and restarted. " + lastLine + crashBack + " Stop code " + stop.Hex + " (" + stop.Name + ")." + sleepLine + wheaLine;
                inc.LikelyCause = stop.Meaning;
                inc.Headline = "Windows crashed with a blue screen at " + when + " (" + stop.Name + "). " + FirstSentence(stop.Meaning);
                inc.Steps.Add(EventKnowledge.StopAdvice(stop));
                string dump = bug != null ? (bug.Get("param2") ?? "") : "";
                if (dump.Length > 0)
                {
                    inc.DumpFile = dump;
                    inc.Steps.Add("Windows saved the crash details to " + dump + ". Tools such as WinDbg or BlueScreenView can read it and often name the driver involved.");
                }
                start.Description = "Crashed with a blue screen (" + stop.Name + ").";
            }
            else if (powerButton.HasValue || longPress)
            {
                inc.Kind = "freeze";
                start.How = "power-button";
                inc.Title = "The PC froze and was turned off with the power button";
                inc.WhatHappened = "Windows did not shut down. " + lastLine + "The power button was held" + (powerButton.HasValue ? " at " + When(powerButton.Value, lastSign) : "") + " to turn it off"
                    + (buttonDump ? " (Windows saved a diagnostic report as it went)" : "") + ". " + backLine + sleepLine + wheaLine;
                inc.LikelyCause = "A freeze with no blue screen usually comes from hardware or a low-level driver: the graphics card or its driver, unstable memory or processor settings (overclock, XMP/EXPO, undervolt), overheating, or the power supply. "
                    + "If the picture stayed on but froze, the graphics driver is the first suspect; if the screens went black, look at the graphics card and power.";
                inc.Headline = "The PC froze at about " + when + " and was turned off with the power button. Windows logged no crash; a freeze like this usually comes from hardware or a low-level driver.";
                FreezeSteps(a, inc);
                start.Description = "Froze and was turned off with the power button.";
            }
            else
            {
                inc.Kind = "power-loss";
                start.How = "freeze";
                inc.Title = "The PC stopped without shutting down";
                inc.WhatHappened = "Windows did not shut down and recorded no stop code. " + lastLine + backLine + sleepLine + wheaLine;
                inc.LikelyCause = "Windows was cut off: most likely a power cut, the reset button or the power cable, or a freeze so hard that Windows could not record a crash (hardware, power supply, overheating, or unstable overclock or memory settings).";
                inc.Headline = "The PC stopped without shutting down at about " + when + ". Windows recorded no crash: most likely a power cut, a reset, or a hard freeze.";
                FreezeSteps(a, inc);
                start.Description = "Stopped without shutting down (no stop code).";
            }
            if (whea != null) inc.Steps.Insert(0, EventKnowledge.Explain(whea).Advice);
            inc.Evidence.AddRange(new[] { fromLastEvent ? lastAlive : null, e, ctx != null ? ctx.Status : null, k41, e6008, bug, whea }.Where(x => x != null).Distinct());
            foreach (var x in inc.Evidence) used.Add(x.Key);
            start.Importance = Importance.Serious;
            start.Incident = inc;
            a.Incidents.Add(inc);
        }

        /// <summary>An update title without its version ("... (Version 1.463.10.0) ..."), for matching a failure with a later install.</summary>
        static string UpdateKey(string name)
        {
            return Regex.Replace(name ?? "", @"\s*\(Version [^)]*\)", "").Trim();
        }

        /// <summary>What to do about restarts Windows Update chooses, depending on how this PC's updates are set now.</summary>
        public static string UpdateRestartAdvice(PcFacts facts)
        {
            if (facts != null && facts.IsHome)
                return "Windows Home cannot be told to wait for you. Set your active hours (Settings > Windows Update > Advanced options) so restarts avoid the times you use the PC, restart yourself soon after updates install, and use \"Pause updates\" when you need a stretch without restarts.";
            if (facts != null && facts.AsksBeforeInstalling)
                return "\"Ask me before installing updates\" is on, so Windows only restarts after an update you installed. Restart yourself right after installing, and Windows has nothing left to restart for.";
            if (facts != null && facts.AskNotToRestart)
                return "This PC asks Windows not to restart while you are signed in, but Windows 11 does not always do as asked. Turn on \"Ask me before installing updates\" on the Windows Update page in Tweak Bench instead: Windows then waits for you to install updates, and only restarts for one you chose.";
            return "To choose the time yourself, turn on \"Ask me before installing updates\" on the Windows Update page in Tweak Bench: Windows then waits for you to install updates, and you restart when it suits you.";
        }

        static void FreezeSteps(EventAnalysis a, Incident inc)
        {
            string bios = a.Facts != null ? a.Facts.BiosLine(inc.LastTime ?? inc.Time) : null;
            inc.Steps.Add("If it was a power cut or someone unplugged the PC, there is nothing to fix.");
            inc.Steps.Add("Update the graphics driver and the motherboard's BIOS/UEFI." + (bios != null ? " This PC has " + bios + "." : ""));
            inc.Steps.Add(a.Facts != null && a.Facts.MemoryAboveStandard
                ? "This PC's memory is " + a.Facts.MemoryLine() + ", so a speed profile (EXPO or XMP) or an overclock is on. Remove overclocks and undervolts and try the memory without its profile for a while. Check temperatures under load."
                : "Remove overclocks and undervolts and try the memory without its XMP/EXPO profile for a while. Check temperatures under load.");
            inc.Steps.Add("If it keeps happening at stock settings, test the memory (MemTest86) and consider the power supply.");
        }

        static string FirstSentence(string text)
        {
            int dot = (text ?? "").IndexOf(". ", StringComparison.Ordinal);
            return dot > 0 ? text.Substring(0, dot + 1) : text;
        }

        /// <summary>The time EventLog 6008 gives for the previous run's end: its binary data (a local SYSTEMTIME), else its text.</summary>
        public static DateTime? Parse6008(LogEvent e)
        {
            if (e == null) return null;
            string hex = e.Get("Binary");
            if (!string.IsNullOrEmpty(hex) && hex.Length >= 32)
            {
                try
                {
                    Func<int, int> word = k => Convert.ToInt32(hex.Substring(k * 4 + 2, 2) + hex.Substring(k * 4, 2), 16);
                    int year = word(0), month = word(1), day = word(3), hour = word(4), minute = word(5), second = word(6), ms = word(7);
                    if (year >= 2000 && year < 2200) return new DateTime(year, month, day, hour, minute, second, ms, DateTimeKind.Local);
                }
                catch (Exception) { }
            }
            string time = e.Get("0"), date = e.Get("1");
            DateTime t;
            if (!string.IsNullOrWhiteSpace(time) && !string.IsNullOrWhiteSpace(date)
                && DateTime.TryParse(date.Trim() + " " + time.Trim(), CultureInfo.CurrentCulture, DateTimeStyles.AssumeLocal, out t)) return t;
            var m = Regex.Match(e.Message ?? "", @"shutdown at (.+?) on (.+?) was unexpected");
            if (m.Success && DateTime.TryParse(m.Groups[2].Value.Trim() + " " + m.Groups[1].Value.Trim(), CultureInfo.CurrentCulture, DateTimeStyles.AssumeLocal, out t)) return t;
            return null;
        }

        // ------------------------------------------------------------------ repeated problems

        static readonly string[] DriveProviders = { "disk", "storahci", "stornvme", "Ntfs", "Microsoft-Windows-Ntfs" };

        /// <summary>Groups events that are less than <paramref name="window"/> apart (from the first of each group).</summary>
        static List<List<LogEvent>> Bursts(List<LogEvent> list, TimeSpan window)
        {
            var bursts = new List<List<LogEvent>>();
            foreach (var e in list.OrderBy(x => x.Time))
            {
                if (bursts.Count == 0 || e.Time - bursts[bursts.Count - 1][0].Time > window) bursts.Add(new List<LogEvent>());
                bursts[bursts.Count - 1].Add(e);
            }
            return bursts;
        }

        static void Grouped(EventAnalysis a, List<LogEvent> events, HashSet<string> used)
        {
            var stops = events.Where(IsStop).Select(e => e.Time).ToList();
            Func<LogEvent, bool> duringShutdown = e => stops.Any(s => s >= e.Time && s <= e.Time.AddMinutes(3));
            var cutOff = a.Incidents.Where(i => i.Kind == "crash" || i.Kind == "freeze" || i.Kind == "power-loss").Select(i => i.Time).ToList();
            Func<LogEvent, bool> beforeCutOff = e => cutOff.Any(t => e.Time >= t.AddMinutes(-3) && e.Time <= t.AddMinutes(1));

            // Unexpected stops whose start-up is not in the range (or was not logged).
            foreach (var k41 in events.Where(e => e.Is(EventKnowledge.KernelPower, 41) && !used.Contains(e.Key)).ToList())
            {
                LogEvent lastAlive = events.LastOrDefault(x => x.Time < k41.Time.AddSeconds(-60) && !IsBootReport(x));
                var near = events.Where(x => !used.Contains(x.Key) && Math.Abs((x.Time - k41.Time).TotalMinutes) <= 10).ToList();
                var start = new StartRecord { Started = k41.Time };
                Unexpected(a, events, start, null, k41, near.FirstOrDefault(x => x.Is("EventLog", 6008)), near.FirstOrDefault(x => x.Is(EventKnowledge.BugCheckProvider, 1001)), lastAlive, used);
            }

            // Blue screens that no start-up record explained.
            foreach (var bug in events.Where(e => e.Is(EventKnowledge.BugCheckProvider, 1001) && !used.Contains(e.Key)))
            {
                var stop = EventKnowledge.StopCodeOf(bug);
                if (a.Incidents.Any(i => i.Kind == "crash" && Math.Abs(((i.LastTime ?? i.Time) - bug.Time).TotalMinutes) < 15)) { used.Add(bug.Key); continue; }
                var inc = new Incident { Kind = "crash", Importance = Importance.Serious, Topic = EventKnowledge.TopicCrashes, Time = bug.Time, Stop = stop,
                    Title = "Blue screen crash" + (stop != null ? ": " + stop.Name : ""),
                    WhatHappened = "Windows crashed with a blue screen and restarted; it reported the crash at " + When(bug.Time) + "." + (stop != null ? " Stop code " + stop.Hex + "." : ""),
                    LikelyCause = stop != null ? stop.Meaning : "Windows hit an error it could not recover from.",
                    Headline = "Windows crashed with a blue screen (reported at " + When(bug.Time) + ")" + (stop != null ? ": " + stop.Name + ". " + FirstSentence(stop.Meaning) : ".") };
                inc.Steps.Add(EventKnowledge.StopAdvice(stop));
                string dump = bug.Get("param2");
                if (!string.IsNullOrEmpty(dump)) { inc.DumpFile = dump; inc.Steps.Add("Windows saved the crash details to " + dump + ". Tools such as WinDbg or BlueScreenView can read it and often name the driver involved."); }
                inc.Evidence.Add(bug);
                used.Add(bug.Key);
                a.Incidents.Add(inc);
            }

            // Overheating.
            Group(a, events.Where(e => e.Is(EventKnowledge.KernelPower, 86)), e => "thermal", "thermal", used, (inc, list) =>
            {
                var x = EventKnowledge.Explain(list[0]);
                inc.Importance = Importance.Serious;
                inc.Topic = EventKnowledge.TopicHardware;
                inc.Title = x.Title + (list.Count > 1 ? " (" + list.Count + " times)" : "");
                inc.WhatHappened = "The PC shut down because a temperature sensor reached its critical limit, " + Occurrences(list) + ".";
                inc.LikelyCause = "Dust, a fan that stopped, a badly seated cooler, or an overclock.";
                inc.Headline = "The PC shut down because it was too hot (" + When(list[list.Count - 1].Time) + ").";
                inc.Steps.Add(x.Advice);
            });

            // Hardware errors (WHEA), fatal and corrected separately.
            Group(a, events.Where(EventKnowledge.IsFatalWhea), e => "fatal", "hardware", used, (inc, list) =>
            {
                inc.Importance = Importance.Serious;
                inc.Topic = EventKnowledge.TopicHardware;
                inc.Title = list.Count == 1 ? EventKnowledge.Explain(list[0]).Title : "Fatal hardware errors (" + list.Count + ")";
                inc.WhatHappened = (list.Count == 1 ? "The hardware reported an error it could not correct " : "The hardware reported errors it could not correct ") + Occurrences(list) + ".";
                inc.LikelyCause = "Usually the processor, memory, a PCI Express card, or an overclock/undervolt that is not stable; sometimes the power supply or the motherboard.";
                inc.Headline = "The hardware reported " + (list.Count == 1 ? "a fatal error" : "fatal errors") + " (" + When(list[list.Count - 1].Time) + ").";
                inc.Steps.Add(EventKnowledge.Explain(list[0]).Advice);
            });
            Group(a, events.Where(e => e.Is(EventKnowledge.Whea) && !EventKnowledge.IsFatalWhea(e) && e.Id != 3), e => EventKnowledge.Explain(e).Title, "hardware", used, (inc, list) =>
            {
                inc.Importance = list.Count >= 5 ? Importance.WorthALook : Importance.ForYourInformation;
                inc.Topic = EventKnowledge.Explain(list[0]).Topic;
                inc.Title = EventKnowledge.Explain(list[0]).Title + (list.Count > 1 ? " (" + list.Count + " times)" : "");
                inc.WhatHappened = (list.Count == 1 ? "The hardware found and fixed an error " : "The hardware found and fixed errors ") + Occurrences(list) + ".";
                inc.LikelyCause = "Corrected errors are handled by the hardware and do no harm by themselves. Many of them mean a part or a setting is close to its limit.";
                inc.Steps.Add(EventKnowledge.Explain(list[0]).Advice);
            });

            // Graphics: driver resets (Display 4101, or Windows' own reports when there is no 4101) and black-screen reports.
            Group(a, events.Where(e => e.Is("Display", 4101) || EventKnowledge.IsGraphicsLiveKernel(e) || ((e.Is("nvlddmkm") || e.Is("amdkmdag")) && e.IsError)), e => "graphics", "graphics", used, (inc, list) =>
            {
                // Each Display 4101 is one reset. Windows' own reports (live kernel events) can repeat a reset, so they count only without any 4101.
                var displays = list.Where(x => x.Is("Display", 4101)).ToList();
                var resets = displays.Count > 0 ? displays : list.Where(EventKnowledge.IsGraphicsReset).ToList();
                int count = displays.Count > 0 ? displays.Count : Bursts(resets, TimeSpan.FromSeconds(30)).Count;
                var blacks = list.Where(EventKnowledge.IsBlackScreenReport).ToList();
                var buttonBlack = blacks.FirstOrDefault(x => EventKnowledge.BlackScreenTrigger(x) == "the power button was held down");
                inc.Importance = Importance.WorthALook;
                inc.Topic = EventKnowledge.TopicGraphics;
                inc.Count = Math.Max(1, count);
                if (resets.Count > 0)
                {
                    inc.Title = "The graphics card stopped responding" + (count > 1 ? " (" + count + " times)" : "");
                    inc.WhatHappened = "The graphics card stopped responding " + (count == 1 ? "at " + When(resets[0].Time) : Times(count, "time") + ", from " + When(resets[0].Time) + " to " + When(resets[resets.Count - 1].Time, resets[0].Time))
                        + ". Each time Windows reset the driver after a few seconds, so the screens may have flickered or gone black briefly.";
                }
                else if (blacks.Count > 0)
                {
                    inc.Title = "Windows captured a black-screen report" + (blacks.Count > 1 ? " (" + blacks.Count + " times)" : "");
                    inc.WhatHappened = "Windows saved diagnostic details about a black or frozen screen " + Occurrences(blacks) + ".";
                }
                else
                {
                    inc.Title = "Graphics driver errors (" + list.Count + ")";
                    inc.WhatHappened = "The graphics driver reported errors " + Occurrences(list) + ".";
                }
                if (resets.Count > 0 && blacks.Count > 0) inc.WhatHappened += " Windows also captured " + Times(blacks.Count, "black-screen report") + ".";
                if (buttonBlack != null) inc.WhatHappened += " One was captured as the power button was held down (" + When(buttonBlack.Time) + "), which means the screen was black or frozen then.";
                inc.LikelyCause = "Usually the graphics driver; also a graphics overclock, heat, or the card's power cables.";
                inc.Steps.Add("Update the graphics driver, or go back to the previous one if this started after an update.");
                inc.Steps.Add("Remove any graphics card overclock or undervolt, check its temperature, and make sure its power cables are firmly in.");
            });

            // Memory test results with errors.
            Group(a, events.Where(e => e.Is(EventKnowledge.MemoryDiagnostics, 1101, 1102)), e => "memory-test", "memory-test", used, (inc, list) =>
            {
                var x = EventKnowledge.Explain(list[0]);
                inc.Importance = Importance.Serious;
                inc.Topic = EventKnowledge.TopicMemory;
                inc.Title = x.Title;
                inc.WhatHappened = "Windows Memory Diagnostic found errors in the RAM " + Occurrences(list) + ".";
                inc.LikelyCause = "A faulty memory module, or memory settings that are not stable.";
                inc.Headline = "Windows' memory test found errors in the RAM (" + When(list[list.Count - 1].Time) + ").";
                inc.Steps.Add(x.Advice);
            });

            // Crash dumps that could not be saved or prepared.
            Group(a, events.Where(e => e.Is("volmgr", 161, 45, 46)), e => e.Id == 161 ? "lost" : "setup", "dump", used, (inc, list) =>
            {
                var x = EventKnowledge.Explain(list[0]);
                inc.Importance = x.Importance;
                inc.Topic = EventKnowledge.TopicCrashes;
                inc.Title = x.Title + (list.Count > 1 ? " (" + list.Count + " times)" : "");
                inc.WhatHappened = x.Meaning + " Windows logged it " + Occurrences(list) + ".";
                inc.Steps.Add(x.Advice);
            });

            // Disks and drives.
            Group(a, events.Where(e => (e.IsError || e.IsWarning) && EventKnowledge.Explain(e).Topic == EventKnowledge.TopicDisks && EventKnowledge.Explain(e).Importance <= Importance.WorthALook),
                e => EventKnowledge.Explain(e).Title, "disk", used, (inc, list) =>
            {
                var x = EventKnowledge.Explain(list[0]);
                bool drive = DriveProviders.Any(p => list[0].Is(p));
                inc.Importance = list[0].Is("disk", 153) && list.Count < 3 ? Importance.ForYourInformation : x.Importance;
                inc.Topic = EventKnowledge.TopicDisks;
                inc.Title = x.Title + (list.Count > 1 ? " (" + list.Count + " times)" : "");
                inc.WhatHappened = x.Meaning + " Windows logged it " + Occurrences(list) + ".";
                inc.LikelyCause = drive ? "The message names the drive (for example \\Device\\Harddisk1). Drive problems tend to get worse, so do not ignore repeats." : "";
                if (x.Importance == Importance.Serious) inc.Headline = x.Title + " (" + When(list[list.Count - 1].Time) + ").";
                if (x.Advice != null) inc.Steps.Add(x.Advice);
            });

            // A .NET program's crash is logged twice (.NET Runtime 1026 and Application Error 1000): keep only the Application Error.
            var appErrors = events.Where(e => e.Is("Application Error", 1000)).ToList();
            foreach (var n in events.Where(e => e.Is(".NET Runtime", 1025, 1026)))
            {
                string app = EventKnowledge.AppName(n);
                if (appErrors.Any(x => Math.Abs((x.Time - n.Time).TotalSeconds) <= 60 && string.Equals(EventKnowledge.AppName(x), app, StringComparison.OrdinalIgnoreCase))) used.Add(n.Key);
            }

            // Test and development programs (build outputs, test runners, probes) crashing say nothing about the PC: one note for all of them.
            // A crash just before Windows stopped unexpectedly stays with the other apps, so its link to the stop is kept.
            var dev = events.Where(e => !used.Contains(e.Key) && (e.Is("Application Error", 1000) || e.Is("Application Hang", 1002) || e.Is(".NET Runtime", 1025, 1026)) && EventKnowledge.IsDevProgram(e) && !beforeCutOff(e)).ToList();
            if (dev.Count > 0)
            {
                var names = dev.Select(EventKnowledge.AppName).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();
                var inc = new Incident { Kind = "app", Importance = Importance.ForYourInformation, Topic = EventKnowledge.TopicApps, Time = dev.Min(x => x.Time), LastTime = dev.Max(x => x.Time),
                    Count = dev.Count, EventTotal = dev.Count,
                    Title = names.Count == 1 ? "A test or development program crashed: " + names[0] : Times(names.Count, "test or development program") + " crashed",
                    WhatHappened = "Programs that look like tests, probes or development builds crashed " + Times(dev.Count, "time") + ": " + string.Join(", ", names.Take(12)) + (names.Count > 12 ? " and " + (names.Count - 12) + " more" : "") + ".",
                    LikelyCause = "Test and development programs often crash on purpose or while being worked on. They do not affect the rest of the PC." };
                inc.Steps.Add("Nothing to do unless you did not expect them to run.");
                inc.Evidence.AddRange(dev.OrderBy(x => x.Time).Skip(Math.Max(0, dev.Count - 50)));
                foreach (var e in dev) used.Add(e.Key);
                a.Incidents.Add(inc);
            }

            // Apps that crashed or froze, one per app; crashes minutes apart are one burst.
            Group(a, events.Where(e => e.Is("Application Error", 1000) || e.Is("Application Hang", 1002) || e.Is(".NET Runtime", 1025, 1026)),
                e => (e.Is("Application Hang") ? "hang:" : "crash:") + EventKnowledge.AppName(e).ToLowerInvariant(), "app", used, (inc, list) =>
            {
                string app = EventKnowledge.AppName(list[0]);
                bool hang = list[0].Is("Application Hang");
                bool shell = EventKnowledge.IsShellProcess(app);
                var bursts = Bursts(list, Burst);
                int atShutdown = bursts.Count(b => b.All(duringShutdown));
                int other = bursts.Count - atShutdown;
                bool nearStop = list.Any(beforeCutOff);
                inc.Count = bursts.Count;
                inc.Importance = other >= 3 || (shell && other > 0) || nearStop ? Importance.WorthALook : Importance.ForYourInformation;
                inc.Topic = shell ? EventKnowledge.TopicGraphics : EventKnowledge.TopicApps;
                inc.Title = app + (hang ? " stopped responding" : " crashed") + (list.Count > 1 ? " (" + list.Count + " times)" : "");
                inc.WhatHappened = app + (hang ? " froze " : " closed unexpectedly ") + Occurrences(list)
                    + (bursts.Count < list.Count && bursts.Count > 0 ? ", in " + Times(bursts.Count, "burst") : "") + "."
                    + (atShutdown > 0 ? " " + (atShutdown == bursts.Count ? (list.Count == 1 ? "It was" : "Each time it was") : atShutdown + " of those were") + " while Windows was shutting down or restarting." : "")
                    + (nearStop ? " It happened just before Windows stopped unexpectedly." : "");
                inc.LikelyCause = shell ? "This is part of Windows' desktop: when it crashes or freezes the screen can go black, or the desktop and taskbar disappear for a moment. Graphics drivers are a common cause."
                    : other == 0 ? "Apps that crash while Windows closes them are usually harmless: Windows was ending them anyway."
                    : "A problem in that app or something it depends on (a plug-in, a driver, its settings).";
                inc.Steps.Add(shell ? "Update the graphics driver. If it keeps happening, run \"Check system files\" on the Repair & tools page."
                    : other == 0 ? "Nothing to do unless the app misbehaves."
                    : hang ? "If it keeps freezing, update or reinstall it." : "If it keeps crashing, update or reinstall it, or check the maker's support page.");
            });

            // Services that crashed.
            Group(a, events.Where(e => e.Is(EventKnowledge.Scm, 7031, 7034)), e => EventKnowledge.ServiceName(e).ToLowerInvariant(), "service", used, (inc, list) =>
            {
                string name = EventKnowledge.ServiceName(list[0]);
                var bursts = Bursts(list, Burst);
                int atShutdown = bursts.Count(b => b.All(duringShutdown));
                int other = bursts.Count - atShutdown;
                inc.Count = bursts.Count;
                inc.Importance = other >= 2 ? Importance.WorthALook : Importance.ForYourInformation;
                inc.Topic = EventKnowledge.TopicServices;
                inc.Title = "The " + name + " service crashed" + (list.Count > 1 ? " (" + list.Count + " times)" : "");
                inc.WhatHappened = "The background service \"" + name + "\" stopped unexpectedly " + Occurrences(list)
                    + (bursts.Count < list.Count && bursts.Count > 0 ? ", in " + Times(bursts.Count, "burst") : "") + "."
                    + (atShutdown > 0 ? " " + (atShutdown == bursts.Count ? (list.Count == 1 ? "It was" : "Each time it was") : atShutdown + " of those were") + " while Windows was shutting down or restarting." : "");
                inc.LikelyCause = other == 0 ? "A service that crashes while Windows closes it is usually harmless." : "A problem in the program the service belongs to.";
                inc.Steps.Add(other == 0 ? "Nothing to do unless the program misbehaves." : "If it keeps happening, update or reinstall the program it belongs to.");
            });

            // Updates that failed and have not installed since.
            // Updates are matched without their version, so a newer Defender definition update clears an older one that failed.
            var installedAt = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
            foreach (var e in events.Where(x => x.Is(EventKnowledge.WindowsUpdate, 19)))
            {
                string n = UpdateKey(EventKnowledge.UpdateName(e));
                if (n == "an update") continue;
                DateTime t;
                if (!installedAt.TryGetValue(n, out t) || e.Time > t) installedAt[n] = e.Time;
            }
            foreach (var e in events.Where(x => x.Is(EventKnowledge.WindowsUpdate, 20)))
            {
                DateTime t;
                if (installedAt.TryGetValue(UpdateKey(EventKnowledge.UpdateName(e)), out t) && t >= e.Time) used.Add(e.Key);
            }
            Group(a, events.Where(e => e.Is(EventKnowledge.WindowsUpdate, 20)), e => UpdateKey(EventKnowledge.UpdateName(e)).ToLowerInvariant(), "update-failed", used, (inc, list) =>
            {
                string name = EventKnowledge.UpdateName(list[list.Count - 1]);
                bool storeApp = Regex.IsMatch(name, @"^9[A-Z0-9]{11}-");
                bool definitions = name.IndexOf("Security Intelligence", StringComparison.OrdinalIgnoreCase) >= 0;
                bool driver = !storeApp && Regex.IsMatch(name, @" - (Net|Display|System|Bluetooth|Audio|Sound|Firmware|Extension|SoftwareComponent|Other hardware|Printer|Camera|MEDIA|USB|HIDClass|SCSIAdapter|Monitor)\b", RegexOptions.IgnoreCase);
                // Store app and Defender definition updates retry by themselves many times a day: only failures that keep coming right now are worth a look.
                bool recent = (a.To - list[list.Count - 1].Time) <= TimeSpan.FromDays(3);
                inc.Importance = (storeApp || definitions) && !(list.Count(x => (a.To - x.Time) <= TimeSpan.FromDays(3)) >= 3 && recent) ? Importance.ForYourInformation : Importance.WorthALook;
                inc.Topic = EventKnowledge.TopicUpdates;
                inc.Title = (storeApp ? "Store app update failed to install: " + EventKnowledge.StoreAppName(name) : EventKnowledge.Explain(list[0]).Title) + (list.Count > 1 ? " (" + list.Count + " tries)" : "");
                string code = EventKnowledge.UpdateError(list[list.Count - 1]);
                inc.WhatHappened = (list.Count == 1 ? "Windows Update tried to install it " + Occurrences(list) + " and it failed" : "Windows Update tried " + Occurrences(list) + ", and it failed each time")
                    + (code != null ? " (error " + code + ")" : "") + ". It has not installed since.";
                inc.LikelyCause = storeApp ? "This is a Microsoft Store app update. Those fail when the app is open at the time, and the Store retries later."
                    : driver ? "This is a device driver offered by Windows Update. Windows retries later, or you can get the driver from the device maker."
                    : "Update failures are often temporary (a busy server, a program holding a file). Windows retries by itself.";
                inc.Steps.Add(storeApp ? "Close the app and let the Microsoft Store retry. Only if it keeps failing for weeks, use \"Reset Windows Update\" on the Repair & tools page." : EventKnowledge.Explain(list[0]).Advice);
            });

            // Windows Update that keeps failing to check or download.
            var checks = events.Where(e => e.Is(EventKnowledge.WindowsUpdate, 25, 31)).ToList();
            if (checks.Count >= 3)
            {
                DateTime last = checks.Max(x => x.Time);
                if (!events.Any(x => x.Is(EventKnowledge.WindowsUpdate, 19, 43) && x.Time > last))
                    Group(a, checks, e => "check", "update-check", used, (inc, list) =>
                    {
                        inc.Importance = Importance.WorthALook;
                        inc.Topic = EventKnowledge.TopicUpdates;
                        inc.Title = "Windows Update keeps failing to check or download (" + list.Count + " times)";
                        string code = EventKnowledge.UpdateError(list[list.Count - 1]);
                        inc.WhatHappened = "Windows Update could not check for or download updates " + Occurrences(list) + (code != null ? " (last error " + code + ")" : "") + ", and nothing has installed since.";
                        inc.LikelyCause = "The PC is not getting updates: often a network or proxy problem, or Windows Update's own files are damaged.";
                        inc.Steps.Add("Use \"Reset Windows Update\" on the Repair & tools page, then check for updates.");
                    });
            }
            foreach (var e in checks) used.Add(e.Key);

            // Restarts Windows Update did by itself.
            foreach (var r in events.Where(e => EventKnowledge.IsUpdateRestart(e) && !used.Contains(e.Key)))
            {
                bool finishing = EventKnowledge.Requester(r.Get("param1")).Contains("finishing");
                var inc = new Incident { Kind = "update-restart", Importance = Importance.ForYourInformation, Topic = EventKnowledge.TopicUpdates, Time = r.Time,
                    Title = "Windows Update restarted the PC",
                    WhatHappened = "At " + When(r.Time) + " Windows Update restarted the PC by itself " + (finishing ? "to finish installing updates" : "to install updates") + ". This is normal.",
                    LikelyCause = "Windows restarts on its own to finish installing updates, normally outside your active hours." };
                inc.Steps.Add(UpdateRestartAdvice(a.Facts));
                inc.Evidence.Add(r);
                used.Add(r.Key);
                a.Incidents.Add(inc);
            }

            // Low memory.
            Group(a, events.Where(e => e.Is("Microsoft-Windows-Resource-Exhaustion-Detector", 2004)), e => "memory", "memory", used, (inc, list) =>
            {
                inc.Importance = Importance.WorthALook;
                inc.Topic = EventKnowledge.TopicMemory;
                inc.Title = "Windows ran low on memory" + (list.Count > 1 ? " (" + list.Count + " times)" : "");
                var top = Regex.Match(list[list.Count - 1].Message ?? "", @"consumed the most virtual memory:\s*(.+)$", RegexOptions.Multiline);
                inc.WhatHappened = "Windows ran short of memory " + Occurrences(list) + "." + (top.Success ? " The biggest users were: " + top.Groups[1].Value.Trim() : "");
                inc.LikelyCause = "A program using far more memory than usual (a leak), many programs open at once, or a page file that is off or too small.";
                inc.Steps.Add("Close the programs named above, update them, and keep the page file on (system managed).");
            });

            // Anything else the knowledge marks as serious or worth a look (registry damage, profile problems, address conflicts...).
            Group(a, events.Where(e => (e.IsError || e.IsWarning || e.Level == 1) && EventKnowledge.Explain(e).Importance <= Importance.WorthALook && EventKnowledge.Explain(e).Known),
                e => EventKnowledge.Explain(e).Title, "other", used, (inc, list) =>
            {
                var x = EventKnowledge.Explain(list[0]);
                inc.Importance = x.Importance;
                inc.Topic = x.Topic;
                inc.Title = x.Title + (list.Count > 1 ? " (" + list.Count + " times)" : "");
                inc.WhatHappened = x.Meaning + " Windows logged it " + Occurrences(list) + ".";
                if (x.Importance == Importance.Serious) inc.Headline = x.Title + " (" + When(list[list.Count - 1].Time) + ").";
                if (x.Advice != null) inc.Steps.Add(x.Advice);
            });
        }

        static void Group(EventAnalysis a, IEnumerable<LogEvent> events, Func<LogEvent, string> key, string kind, HashSet<string> used, Action<Incident, List<LogEvent>> fill)
        {
            foreach (var g in events.Where(e => !used.Contains(e.Key)).ToList().GroupBy(key))
            {
                var list = g.OrderBy(e => e.Time).ToList();
                if (list.Count == 0) continue;
                var inc = new Incident { Kind = kind, Time = list[0].Time, LastTime = list[list.Count - 1].Time, Count = list.Count, EventTotal = list.Count };
                fill(inc, list);
                inc.Steps.RemoveAll(string.IsNullOrWhiteSpace);
                inc.Evidence.AddRange(list.Count > 50 ? list.Skip(list.Count - 50) : list);
                foreach (var e in list) used.Add(e.Key);
                a.Incidents.Add(inc);
            }
        }

        // ------------------------------------------------------------------ links between problems

        static void Related(EventAnalysis a)
        {
            var crashes = a.Incidents.Where(i => i.Kind == "crash" && i.Stop != null && (i.Stop.Kind == "memory" || i.Stop.Kind == "hardware")).ToList();
            var hardware = a.Incidents.Where(i => (i.Kind == "hardware" || i.Kind == "memory-test") && i.Importance <= Importance.WorthALook).ToList();
            foreach (var inc in a.Incidents.Where(i => i.Kind == "stuck-restart" || i.Kind == "freeze" || i.Kind == "power-loss"))
            {
                var crash = crashes.Where(c => c != inc && (c.Time - inc.Time).Duration() <= RelatedWindow).OrderBy(c => (c.Time - inc.Time).Duration()).FirstOrDefault();
                var hw = hardware.Where(h => ((h.LastTime ?? h.Time) - inc.Time).Duration() <= RelatedWindow).OrderBy(h => ((h.LastTime ?? h.Time) - inc.Time).Duration()).FirstOrDefault();
                var notes = new List<string>();
                if (crash != null)
                {
                    int days = Math.Abs((inc.Time.Date - crash.Time.Date).Days);
                    string gap = days == 0 ? "the same day" : days == 1 ? (crash.Time < inc.Time ? "the day before" : "the day after") : days + " days " + (crash.Time < inc.Time ? "earlier" : "later");
                    notes.Add("a blue screen " + gap + " (" + When(crash.Time) + ", " + crash.Stop.Name + ", which usually means " + (crash.Stop.Kind == "memory" ? "unstable or faulty memory" : "a hardware or stability problem") + ")");
                }
                if (hw != null) notes.Add("hardware errors (" + hw.Title.ToLowerInvariant() + ")");
                if (notes.Count == 0) continue;
                inc.LikelyCause += " There was also " + string.Join(" and ", notes) + ". Two problems within a few days make a memory or stability cause more likely, but do not prove it.";
            }
        }

        static void Headline(EventAnalysis a)
        {
            if (a.EventCount == 0)
            {
                a.HeadlineImportance = Importance.ForYourInformation;
                a.Headline = "No events could be read for this time range.";
                return;
            }
            var serious = a.Incidents.Where(i => i.Importance == Importance.Serious).ToList();
            var worth = a.Incidents.Where(i => i.Importance == Importance.WorthALook).ToList();
            int minor = a.CountOf(Importance.ForYourInformation);
            string[] stopKinds = { "crash", "freeze", "power-loss", "stuck-restart" };
            if (serious.Count > 0)
            {
                var latest = serious.OrderByDescending(i => i.LastTime ?? i.Time).First();
                a.HeadlineImportance = Importance.Serious;
                var others = serious.Where(i => i != latest).OrderByDescending(i => i.LastTime ?? i.Time).ToList();
                a.Headline = (latest.Headline ?? latest.Title + " (" + When(latest.Time) + ").")
                    + (others.Count > 0 ? " Also: " + string.Join("; ", others.Take(2).Select(i => i.Title + " (" + When(i.Time) + ")")) + (others.Count > 2 ? " and " + Times(others.Count - 2, "more") : "") + "." : "")
                    + (worth.Count > 0 ? " " + Times(worth.Count, "other thing", "other things") + " worth a look." : "");
            }
            else if (worth.Count > 0)
            {
                a.HeadlineImportance = Importance.WorthALook;
                var first = worth.FirstOrDefault(i => Array.IndexOf(stopKinds, i.Kind) >= 0) ?? worth[0];
                bool stopped = Array.IndexOf(stopKinds, first.Kind) >= 0;
                a.Headline = (stopped ? (first.Headline ?? first.Title + ".") + (worth.Count > 1 ? " " + Times(worth.Count - 1, "other thing", "other things") + " worth a look." : "")
                    : "No crashes or freezes. " + Times(worth.Count, "thing", "things") + " worth a look, starting with: " + first.Title + ".");
            }
            else
            {
                a.HeadlineImportance = Importance.ForYourInformation;
                a.Headline = "No crashes, freezes or serious problems found." + (minor > 0 ? " " + Times(minor, "minor note", "minor notes") + " below." : "");
            }
        }

        // ------------------------------------------------------------------ formatting

        /// <summary>"3:00 AM today", "8:12 PM yesterday", "9:23 AM on Tue 10 Nov". With <paramref name="sameDayAs"/>, the day is left out when it matches.</summary>
        public static string When(DateTime t, DateTime? sameDayAs = null, DateTime? now = null)
        {
            string time = t.ToString("t", CultureInfo.CurrentCulture);
            if (sameDayAs.HasValue && sameDayAs.Value.Date == t.Date) return time;
            DateTime today = (now ?? DateTime.Now).Date;
            if (t.Date == today) return time + " today";
            if (t.Date == today.AddDays(-1)) return time + " yesterday";
            return time + " on " + t.ToString(t.Year == today.Year ? "ddd d MMM" : "ddd d MMM yyyy", CultureInfo.CurrentCulture);
        }

        /// <summary>"45 seconds", "12 minutes", "5 hours 36 minutes", "2 days 3 hours".</summary>
        public static string Duration(TimeSpan d)
        {
            if (d < TimeSpan.Zero) d = TimeSpan.Zero;
            if (d.TotalMinutes < 1) return Times((int)Math.Floor(d.TotalSeconds), "second");
            if (d.TotalHours < 1) return Times((int)Math.Floor(d.TotalMinutes), "minute");
            if (d.TotalDays < 1) { int m = d.Minutes; return Times((int)d.TotalHours, "hour") + (m > 0 ? " " + Times(m, "minute") : ""); }
            return Times((int)d.TotalDays, "day") + (d.Hours > 0 ? " " + Times(d.Hours, "hour") : "");
        }

        static string Times(int n, string one, string many = null) { return n.ToString("N0", CultureInfo.CurrentCulture) + " " + (n == 1 ? one : many ?? one + "s"); }

        /// <summary>"45 seconds", or "about 2 minutes" from 90 seconds on.</summary>
        public static string Approx(double seconds)
        {
            if (seconds < 90) return Times((int)Math.Round(seconds), "second");
            if (seconds < 3600) return "about " + Times((int)Math.Round(seconds / 60), "minute");
            return Duration(TimeSpan.FromSeconds(seconds));
        }

        /// <summary>"at 9:01 AM on Thu 12 Nov", or "3 times, from 6:33 PM on Sun 8 Nov to 7:58 AM on Thu 12 Nov".</summary>
        static string Occurrences(List<LogEvent> list)
        {
            if (list.Count == 0) return "";
            if (list.Count == 1) return "at " + When(list[0].Time);
            return Times(list.Count, "time") + ", from " + When(list[0].Time) + " to " + When(list[list.Count - 1].Time, list[0].Time);
        }
    }

    /// <summary>The analysis as plain text (the "Copy report" button and the --event-report command).</summary>
    public static class EventReport
    {
        public static string Text(EventAnalysis a, string header = null, IEnumerable<string> problems = null)
        {
            var sb = new StringBuilder();
            Func<DateTime, string> full = t => t.ToString("ddd d MMM yyyy", CultureInfo.CurrentCulture) + " " + t.ToString("t", CultureInfo.CurrentCulture);
            sb.AppendLine(header ?? "Tweak Bench event report");
            sb.AppendLine("From " + full(a.From) + " to " + full(a.To) + ". " + a.EventCount.ToString("N0", CultureInfo.CurrentCulture) + " events read ("
                + a.ErrorCount.ToString("N0", CultureInfo.CurrentCulture) + " errors, " + a.WarningCount.ToString("N0", CultureInfo.CurrentCulture) + " warnings).");
            if (a.Facts != null)
            {
                string bios = a.Facts.BiosLine(a.To), memory = a.Facts.MemoryLine();
                if (bios != null) sb.AppendLine("PC: " + bios + ".");
                if (memory != null) sb.AppendLine("Memory: " + memory + ".");
            }
            if (problems != null) foreach (string p in problems) sb.AppendLine("Note: " + p);
            sb.AppendLine();
            sb.AppendLine("IN SHORT: " + a.Headline);
            sb.AppendLine();
            sb.AppendLine("WHAT MATTERS");
            var main = a.Incidents.Where(i => i.Importance <= Importance.WorthALook).ToList();
            var smaller = a.Incidents.Where(i => i.Importance > Importance.WorthALook).ToList();
            if (main.Count == 0) sb.AppendLine("Nothing serious or worth a look.");
            int n = 0;
            foreach (var i in main)
            {
                n++;
                sb.AppendLine();
                string when = i.LastTime.HasValue && i.Count > 1 && i.LastTime.Value.Date != i.Time.Date ? EventAnalyzer.When(i.Time) + " to " + EventAnalyzer.When(i.LastTime.Value) : EventAnalyzer.When(i.Time);
                sb.AppendLine(n + ". [" + EventKnowledge.ImportanceName(i.Importance) + "] " + i.Title + " (" + when + ")");
                sb.AppendLine("   What happened: " + i.WhatHappened);
                if (!string.IsNullOrEmpty(i.LikelyCause)) sb.AppendLine("   Likely cause: " + i.LikelyCause);
                foreach (string s in i.Steps) sb.AppendLine("   - " + s);
                sb.AppendLine("   Events" + (i.EventTotal > i.Evidence.Count ? " (newest " + i.Evidence.Count + " of " + i.EventTotal + ")" : "") + ":");
                foreach (var e in i.Evidence.OrderByDescending(x => x.Time).ThenByDescending(x => x.RecordId).Take(12))
                    sb.AppendLine("     " + e.Time.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + "  " + e.Log + " / " + EventKnowledge.FriendlyProvider(e.Provider) + " " + e.Id + ": " + EventKnowledge.Explain(e).Title);
                if (i.Evidence.Count > 12) sb.AppendLine("     ... and " + (i.Evidence.Count - 12) + " more");
            }
            if (smaller.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine("SMALLER THINGS (" + smaller.Count + ") - worth knowing, not worth worrying about");
                foreach (var i in smaller)
                {
                    string when = i.LastTime.HasValue && i.Count > 1 && i.LastTime.Value.Date != i.Time.Date ? EventAnalyzer.When(i.Time) + " to " + EventAnalyzer.When(i.LastTime.Value) : EventAnalyzer.When(i.Time);
                    sb.AppendLine("- " + i.Title + " (" + when + ")");
                }
            }
            sb.AppendLine();
            sb.AppendLine("START-UPS AND SHUTDOWNS (newest first)");
            if (a.Starts.Count == 0) sb.AppendLine("Windows did not start in this time range.");
            foreach (var s in a.Starts)
                sb.AppendLine("- " + full(s.Started) + ": Windows started. Before that: " + s.Description
                    + (s.FirmwareSeconds > 0 ? " (PC's own start-up: " + EventAnalyzer.Approx(s.FirmwareSeconds) + ")" : ""));
            return sb.ToString().TrimEnd();
        }
    }
}
