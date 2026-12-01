using System;
using System.Collections.Generic;
using System.Linq;
using TweakBench.Tools;

namespace TweakBench.Tests
{
    /// <summary>Tests for the Event viewer's explanations and analysis. Synthetic events only; the real logs are never read.</summary>
    public static class EventTests
    {
        public static void Run(T t)
        {
            Explanations(t);
            StopCodes(t);
            StuckRestart(t);
            BlueScreen(t);
            PowerButton(t);
            CleanShutdownIsNotAProblem(t);
            Grouping(t);
            DemoAndReport(t);
            QueryText(t);
            XmlData(t);
            Formatting(t);
            Binary6008(t);
            FirmwareAndUpdateLink(t);
            UpdateRestartLimits(t);
            RelatedOnlyWhenClose(t);
            LoneKernelPower41(t);
            UpdateInstalledBeforeFailure(t);
            GraphicsCounting(t);
            CrashBursts(t);
            Headlines(t);
            PowerButtonDetails(t);
            KnowledgeFixes(t);
            FactsInAdvice(t);
            Ordering(t);
            Acknowledged(t);
            ReportEventsNewestFirst(t);
        }

        static void Binary6008(T t)
        {
            // The real event from this PC's log: a local SYSTEMTIME (2026-11-10 09:23:04.055) then the same time in UTC.
            var e = EventSamples.Make(Day, "System", "EventLog", 6008, 2, "The previous system shutdown at 9:23:04 AM on 11/10/2026 was unexpected.",
                "0", "", "1", "", "Binary", "EA070B0002000A000900170004003700EA070B0002000A000E00170004003700201C00003C00000001000000201C000001000000100E000001000000FBFFFFFF");
            t.Equal(new DateTime(2026, 11, 10, 9, 23, 4, 55), EventAnalyzer.Parse6008(e) ?? DateTime.MinValue, "6008 time from its binary data, whatever the language");
            var text = EventSamples.Make(Day, "System", "EventLog", 6008, 2, "The previous system shutdown at 9:23:04 AM on 11/10/2026 was unexpected.");
            t.Check(EventAnalyzer.Parse6008(text).HasValue, "6008 time from the message when there is no binary data");
        }

        static List<LogEvent> WithAfter(List<LogEvent> list)
        {
            DateTime back = Day.AddHours(8).AddMinutes(36).AddSeconds(53);
            list.Add(EventSamples.Firmware(back, 116905));
            list.Add(EventSamples.Firmware(Day.AddDays(-1).AddHours(8), 115243));
            list.Add(EventSamples.RestartRequest(back.AddMinutes(1), @"C:\WINDOWS\servicing\TrustedInstaller.exe", "Operating System: Upgrade (Planned)"));
            list.Add(EventSamples.UpdateInstalled(back.AddMinutes(6), "2026-11 Security Update (KB5132061) (26300.9974)"));
            list.Add(EventSamples.UpdateInstalled(back.AddMinutes(7), "Security Intelligence Update for Microsoft Defender Antivirus - KB2267602 (Version 1.463.296.0)"));
            return list;
        }

        static void FirmwareAndUpdateLink(T t)
        {
            var a = EventAnalyzer.Analyze(WithAfter(LastNight()), Day.AddDays(-7), Day.AddHours(9));
            var stuck = a.Incidents.First(i => i.Kind == "stuck-restart");
            t.Check(stuck.WhatHappened.Contains("as usual for this PC") && stuck.WhatHappened.Contains("something held it"), "a normal firmware time means it was held, not slow (" + stuck.WhatHappened + ")");
            t.Check(stuck.WhatHappened.Contains("restarted it again to finish installing updates"), "the second Windows Update restart is linked");
            t.Check(stuck.WhatHappened.Contains("KB5132061") && !stuck.WhatHappened.Contains("KB2267602"), "the update installed afterwards is named (not the Defender definitions)");
            t.Check(a.Incidents.All(i => i.Kind != "update-restart"), "the linked restart is not a separate card");
            t.Check(a.UsualFirmwareSeconds > 100, "the usual firmware time is known");
            t.Equal(117.0, a.Starts.First().FirmwareSeconds, "firmware seconds on the start record");
            t.Check(EventReport.Text(a).Contains("PC's own start-up: about 2 minutes"), "the report shows the firmware time");
        }

        static void UpdateRestartLimits(T t)
        {
            Func<string, int, Incident> run = (process, minutes) =>
            {
                var list = new List<LogEvent>
                {
                    EventSamples.RestartRequest(Day.AddHours(3), process, process.Contains("explorer") ? "Other (Planned)" : "Operating System: Service pack (Planned)"),
                    EventSamples.Action(Day.AddHours(3).AddSeconds(5)),
                    EventSamples.Stop(Day.AddHours(3).AddSeconds(9)),
                    EventSamples.Start(Day.AddHours(3).AddSeconds(9).AddMinutes(minutes)),
                };
                return EventAnalyzer.Analyze(list, Day, Day.AddHours(9)).Incidents.FirstOrDefault(i => i.Kind == "slow-restart" || i.Kind == "stuck-restart");
            };
            const string wu = @"C:\WINDOWS\uus\AMD64\MoUsoCoreWorker.exe", me = @"C:\Windows\explorer.exe";
            t.Check(run(wu, 15) == null, "a 15-minute Windows Update restart is normal (updates install)");
            var slow = run(wu, 25);
            t.Check(slow != null && slow.Kind == "slow-restart" && slow.Importance == Importance.ForYourInformation, "a 25-minute Windows Update restart is only slow");
            t.Check(slow != null && slow.LikelyCause.Contains("updates finish installing"), "a slow update restart mentions updates");
            var mine = run(me, 15);
            t.Check(mine != null && mine.Kind == "stuck-restart" && mine.Importance == Importance.WorthALook, "a 15-minute restart you asked for is worth a look");
            var long1 = run(wu, 90);
            t.Check(long1 != null && long1.Kind == "stuck-restart" && long1.Importance == Importance.WorthALook, "90 minutes after a Windows Update restart is stuck");

            // A Windows upgrade started from Setup (ISO, Media Creation Tool) gets the long limits too, and says so.
            Func<int, Incident> upgrade = minutes =>
            {
                var list = new List<LogEvent>
                {
                    EventSamples.RestartRequest(Day.AddHours(1), @"C:\$WINDOWS.~BT\Sources\SetupHost.exe", "Operating System: Upgrade (Planned)"),
                    EventSamples.Action(Day.AddHours(1).AddSeconds(5)),
                    EventSamples.Stop(Day.AddHours(1).AddSeconds(9)),
                    EventSamples.Start(Day.AddHours(1).AddSeconds(9).AddMinutes(minutes)),
                };
                return EventAnalyzer.Analyze(list, Day, Day.AddHours(9)).Incidents.FirstOrDefault(i => i.Kind == "slow-restart" || i.Kind == "stuck-restart");
            };
            var up45 = upgrade(45);
            t.Check(up45 != null && up45.Kind == "slow-restart" && up45.Importance == Importance.ForYourInformation && up45.LikelyCause.Contains("upgrade"), "a 45-minute Windows upgrade is only slow");
            var up90 = upgrade(90);
            t.Check(up90 != null && up90.Kind == "stuck-restart" && up90.Headline.Contains("to install an upgrade") && up90.LikelyCause.StartsWith("This restart was for a Windows upgrade"), "a 90-minute upgrade explains the upgrade first");
        }

        static void RelatedOnlyWhenClose(T t)
        {
            DateTime c = Day.AddDays(-10).AddHours(9);
            var far = new List<LogEvent> { EventSamples.Start(c.AddMinutes(11)), EventSamples.Kp41(c.AddMinutes(11).AddSeconds(30), 0x4E), EventSamples.BugCheck(c.AddMinutes(11).AddSeconds(55), 0x4E) };
            var a = EventAnalyzer.Analyze(far.Concat(LastNight()).ToList(), Day.AddDays(-30), Day.AddHours(9));
            t.Check(!a.Incidents.First(i => i.Kind == "stuck-restart").LikelyCause.Contains("PFN_LIST_CORRUPT"), "a blue screen 10 days earlier is not linked");
            var b = EventAnalyzer.Analyze(new List<LogEvent> { EventSamples.Start(Day.AddDays(-2)), EventSamples.Make(Day.AddDays(-2).AddHours(1), "System", EventKnowledge.Whea, 19, 3, "A corrected hardware error has occurred.\r\nComponent: Processor Core") }
                .Concat(LastNight()).ToList(), Day.AddDays(-7), Day.AddHours(9));
            t.Check(!b.Incidents.First(i => i.Kind == "stuck-restart").LikelyCause.Contains("hardware errors"), "a single corrected hardware error is not presented as a cause");
            var both = EventAnalyzer.Analyze(EventSamples.Demo(Day.AddHours(9).AddMinutes(30)), Day.AddDays(-7), Day.AddHours(9).AddMinutes(30));
            string cause = both.Incidents.First(i => i.Kind == "stuck-restart").LikelyCause;
            t.Check(cause.Contains("do not prove it"), "a linked blue screen is worded with care (" + cause + ")");
            t.Check(cause.Contains("a blue screen 4 days earlier"), "the gap is counted in calendar days (Tue to Sat is 4 days)");
        }

        static void LoneKernelPower41(T t)
        {
            var a = EventAnalyzer.Analyze(new List<LogEvent> { EventSamples.Kp41(Day.AddHours(2), 0x124) }, Day, Day.AddHours(3));
            t.Check(a.Incidents.Any(i => i.Kind == "crash" && i.Stop != null && i.Stop.Name == "WHEA_UNCORRECTABLE_ERROR"), "a 41 without its start-up is still a crash");
            var b = EventAnalyzer.Analyze(new List<LogEvent> { EventSamples.Kp41(Day.AddHours(2)) }, Day, Day.AddHours(3));
            t.Check(b.Incidents.Any(i => i.Kind == "power-loss") && b.HeadlineImportance == Importance.Serious, "a lone 41 without a stop code is a stop without shutdown");
        }

        static void UpdateInstalledBeforeFailure(T t)
        {
            var a = EventAnalyzer.Analyze(new List<LogEvent> { EventSamples.UpdateInstalled(Day.AddHours(1), "Paint"), EventSamples.UpdateFailed(Day.AddHours(5), "Paint") }, Day, Day.AddHours(6));
            t.Check(a.Incidents.Any(i => i.Kind == "update-failed"), "a failure after an earlier install is still reported");
            var d = EventAnalyzer.Analyze(new List<LogEvent> { EventSamples.UpdateFailed(Day.AddHours(5), "Realtek Semiconductor Corp. - Net - 10.68.1003.2025") }, Day, Day.AddHours(6));
            t.Check(d.Incidents.First().LikelyCause.Contains("device driver"), "a failed driver update is called a driver, not a Store app");
            const string store = "9PM9DFQRDH3F-B9ECED6F.ArmouryCrate";
            var old = EventAnalyzer.Analyze(Enumerable.Range(0, 3).Select(i => EventSamples.UpdateFailed(Day.AddDays(-25 + i), store)).ToList(), Day.AddDays(-30), Day);
            t.Equal("Store app update failed to install: ArmouryCrate (3 tries)", old.Incidents.Single().Title, "a Store app update has a friendly name");
            t.Equal(Importance.ForYourInformation, old.Incidents.Single().Importance, "old Store app update failures are only for information");
            t.Check(old.Incidents.Single().Steps.Single().StartsWith("Close the app and let the Microsoft Store retry"), "Store app failures get Store advice");
            var now = EventAnalyzer.Analyze(Enumerable.Range(0, 3).Select(i => EventSamples.UpdateFailed(Day.AddHours(-30 + i * 10), store)).ToList(), Day.AddDays(-30), Day);
            t.Equal(Importance.WorthALook, now.Incidents.Single().Importance, "a Store app update failing again and again right now is worth a look");
            t.Equal("WindowsNotepad", EventKnowledge.StoreAppName("9MSMLRH6LZF3-Microsoft.WindowsNotepad"), "Store app name without id and publisher");
            const string defs = "Security Intelligence Update for Microsoft Defender Antivirus - KB2267602 (Version {0}) - Current Channel (Broad)";
            var newer = EventAnalyzer.Analyze(new List<LogEvent> { EventSamples.UpdateFailed(Day.AddHours(1), string.Format(defs, "1.463.10.0")), EventSamples.UpdateInstalled(Day.AddHours(2), string.Format(defs, "1.463.12.0")) }, Day, Day.AddHours(3));
            t.Equal(0, newer.Incidents.Count, "a newer definition update that installed clears an older one that failed");
            var once = EventAnalyzer.Analyze(new List<LogEvent> { EventSamples.UpdateFailed(Day.AddHours(1), string.Format(defs, "1.463.10.0")) }, Day, Day.AddHours(3));
            t.Equal(Importance.ForYourInformation, once.Incidents.Single().Importance, "a single definition update failure is only for information");
        }

        static void GraphicsCounting(T t)
        {
            DateTime g = Day.AddHours(20);
            var pair = EventAnalyzer.Analyze(new List<LogEvent> { EventSamples.DisplayReset(g), EventSamples.LiveKernel(g.AddMinutes(2), "141") }, Day, Day.AddDays(1));
            t.Equal("The graphics card stopped responding", pair.Incidents.Single(i => i.Kind == "graphics").Title, "a reset logged twice (4101 + report) counts once");
            var chain = EventAnalyzer.Analyze(new[] { 0, 20, 40, 60 }.Select(s => EventSamples.DisplayReset(g.AddSeconds(s))).ToList(), Day, Day.AddDays(1));
            t.Equal("The graphics card stopped responding (4 times)", chain.Incidents.Single(i => i.Kind == "graphics").Title, "resets seconds apart all count");
            var reports = EventAnalyzer.Analyze(new[] { 0, 20, 40, 60 }.Select(s => EventSamples.LiveKernel(g.AddSeconds(s), "141")).ToList(), Day, Day.AddDays(1));
            t.Equal("The graphics card stopped responding (2 times)", reports.Incidents.Single(i => i.Kind == "graphics").Title, "repeated reports are grouped by 30 seconds");
            var black = EventAnalyzer.Analyze(new List<LogEvent> { EventSamples.LiveKernel(g, "1a8", "8") }, Day, Day.AddDays(1));
            var bi = black.Incidents.Single(i => i.Kind == "graphics");
            t.Check(bi.Title.StartsWith("Windows captured a black-screen report") && bi.WhatHappened.Contains("power button was held"), "a black-screen report is not a reset, and names the power button (" + bi.WhatHappened + ")");
            t.Check(EventKnowledge.Explain(EventSamples.LiveKernel(g, "1a1")).Title.Contains("desktop"), "1a1 is the desktop, not the graphics card");
        }

        static void CrashBursts(T t)
        {
            DateTime r = Day.AddHours(21);
            var list = Enumerable.Range(0, 6).Select(i => EventSamples.AppCrash(r.AddSeconds(i), "AnvilAide.Tests.exe")).ToList();
            list.AddRange(new[] { EventSamples.ServiceCrash(Day.AddHours(10), "ChatGPT"), EventSamples.ServiceCrash(Day.AddHours(10).AddSeconds(37), "ChatGPT") });
            list.Add(EventSamples.AppCrash(Day.AddHours(12), "dwm.exe"));
            var a = EventAnalyzer.Analyze(list, Day, Day.AddDays(1));
            var app = a.Incidents.Single(i => i.Title.Contains("AnvilAide.Tests.exe"));
            t.Equal(Importance.ForYourInformation, app.Importance, "a test program crashing is only for information");
            t.Equal("A test or development program crashed: AnvilAide.Tests.exe", app.Title, "test programs are one note");
            var burst = EventAnalyzer.Analyze(Enumerable.Range(0, 6).Select(i => EventSamples.AppCrash(r.AddSeconds(i), "Editor.exe")).ToList(), Day, Day.AddDays(1)).Incidents.Single();
            t.Check(burst.Importance == Importance.ForYourInformation && burst.WhatHappened.Contains("in 1 burst"), "six crashes in a few seconds are one burst, not worth a look");
            var devs = new List<LogEvent> { EventSamples.AppCrash(r, "WorkspaceChecks.exe"), EventSamples.AppCrash(r.AddHours(1), "ForgeProbe.exe"), EventSamples.AppCrash(r.AddHours(2), "Spike.exe") };
            var built = EventSamples.AppCrash(r.AddHours(3), "MyTool.exe");
            built.Data["AppPath"] = @"C:\src\MyTool\bin\Debug\net8.0\MyTool.exe";
            devs.Add(built);
            for (int i = 0; i < 3; i++) devs.Add(EventSamples.AppCrash(r.AddHours(4 + i), "Tests.exe"));
            var d = EventAnalyzer.Analyze(devs, Day, Day.AddDays(1));
            t.Equal(1, d.Incidents.Count, "all test and development programs are one note");
            t.Check(d.Incidents[0].Title == "5 test or development programs crashed" && d.Incidents[0].Importance == Importance.ForYourInformation, "the note counts programs and is only for information (" + d.Incidents[0].Title + ")");
            foreach (string ordinary in new[] { "Aac3572MbHal_x86.exe", "Game.exe", "speedtest.exe", "Ookla Speedtest.exe", "latest.exe", "contest.exe", "PCHealthCheck.exe" })
                t.Check(!EventKnowledge.IsDevProgram(EventSamples.AppCrash(r, ordinary)), ordinary + " is not called a test program");
            foreach (string devName in new[] { "UiTests.exe", "WorkspaceChecks.exe", "AnvilAide.Tests.exe", "probe.exe", "my-tests.exe", "testhost.exe" })
                t.Check(EventKnowledge.IsDevProgram(EventSamples.AppCrash(r, devName)), devName + " is a test program");
            var installed = EventSamples.AppCrash(r, "Tool.exe");
            installed.Data["AppPath"] = @"C:\Program Files\Vendor\build\Tool.exe";
            t.Check(!EventKnowledge.IsDevProgram(installed), "an installed program under a folder named build is not a test program");
            t.Equal(Importance.ForYourInformation, a.Incidents.Single(i => i.Kind == "service").Importance, "a service failing twice in a minute is one burst");
            var dotnet = EventAnalyzer.Analyze(new List<LogEvent>
            {
                EventSamples.Make(Day.AddHours(9), "Application", ".NET Runtime", 1026, 2, "Application: Editor.exe\r\nFramework Version: v4.0.30319\r\nDescription: The process was terminated due to an unhandled exception."),
                EventSamples.AppCrash(Day.AddHours(9).AddSeconds(1), "Editor.exe", "KERNELBASE.dll"),
                EventSamples.Make(Day.AddHours(11), "Application", ".NET Runtime", 1026, 2, "Application: Other.exe\r\nDescription: The process was terminated due to an unhandled exception."),
            }, Day, Day.AddDays(1));
            t.Equal("Editor.exe crashed", dotnet.Incidents.Single(i => i.Title.StartsWith("Editor.exe")).Title, "a .NET crash logged twice counts once");
            t.Check(dotnet.Incidents.Any(i => i.Title == "Other.exe crashed"), "a .NET crash with only its .NET event is still counted");
            var dwm = a.Incidents.Single(i => i.Title.StartsWith("dwm.exe"));
            t.Check(dwm.Importance == Importance.WorthALook && dwm.Topic == EventKnowledge.TopicGraphics, "a crash of the desktop window manager is worth a look");
        }

        static void Headlines(T t)
        {
            var none = EventAnalyzer.Analyze(new List<LogEvent>(), Day, Day.AddDays(1));
            t.Equal("No events could be read for this time range.", none.Headline, "no events is not 'nothing wrong'");
            var minor = EventAnalyzer.Analyze(new List<LogEvent> { EventSamples.AppCrash(Day.AddHours(3), "Tool.exe") }, Day, Day.AddDays(1));
            t.Equal("No crashes, freezes or serious problems found. 1 minor note below.", minor.Headline, "all clear with minor notes");
            var worthStuck = new List<LogEvent> { EventSamples.RestartRequest(Day.AddHours(3), @"C:\Windows\explorer.exe", "Other (Planned)"), EventSamples.Action(Day.AddHours(3).AddSeconds(5)), EventSamples.Stop(Day.AddHours(3).AddSeconds(9)), EventSamples.Start(Day.AddHours(3).AddMinutes(15)) };
            var w = EventAnalyzer.Analyze(worthStuck, Day, Day.AddDays(1));
            t.Check(!w.Headline.StartsWith("No crashes or freezes"), "a stuck restart is not described as 'no crashes or freezes' (" + w.Headline + ")");
            worthStuck.Add(EventSamples.Make(Day.AddHours(5), "System", "volmgr", 46, 2, "Crash dump initialization failed!"));
            var w2 = EventAnalyzer.Analyze(worthStuck, Day, Day.AddDays(1));
            t.Check(w2.Headline.StartsWith("Windows closed normally at "), "the headline names the stuck restart even when a newer item sorts first (" + w2.Headline + ")");
            var demo = EventAnalyzer.Analyze(EventSamples.Demo(Day.AddHours(9).AddMinutes(30)), Day.AddDays(-7), Day.AddHours(9).AddMinutes(30));
            t.Check(demo.Headline.Contains("Also: Blue screen crash: PFN_LIST_CORRUPT"), "other serious problems are named (" + demo.Headline + ")");
        }

        static void PowerButtonDetails(T t)
        {
            DateTime f = Day.AddHours(17);
            var stale = new List<LogEvent>
            {
                EventSamples.Make(f, "System", "Microsoft-Windows-DNS-Client", 1014, 3, "Name resolution timed out."),
                EventSamples.Start(f.AddMinutes(5)),
                EventSamples.Kp41(f.AddMinutes(5).AddSeconds(20), 0, Day.AddHours(8).ToUniversalTime().ToFileTimeUtc()),
            };
            var a = EventAnalyzer.Analyze(stale, Day, Day.AddDays(1));
            t.Check(a.Incidents.Any(i => i.Kind == "power-loss") && a.Incidents.All(i => i.Kind != "freeze"), "an earlier, unrelated power button press does not make a power cut a freeze");
            var hold = EventAnalyzer.Analyze(new List<LogEvent> { EventSamples.Start(f), EventSamples.Kp41(f.AddSeconds(20), 0x1C8) }, Day, Day.AddDays(1));
            t.Check(hold.Incidents.Any(i => i.Kind == "freeze" && i.Stop == null), "stop code 0x1C8 (power button held) is a freeze, not a crash");
        }

        static void KnowledgeFixes(T t)
        {
            t.Equal("driver", EventKnowledge.Stop(0x4E, 0x7).Kind, "0x4E with parameter 7 is a driver bug");
            t.Equal("memory", EventKnowledge.Stop(0x4E, 0x6).Kind, "0x4E with parameter 6 is memory");
            t.Equal("driver", EventKnowledge.Stop(0x19).Kind, "BAD_POOL_HEADER is a driver problem first");
            t.Equal("KERNEL_MODE_EXCEPTION_NOT_HANDLED", EventKnowledge.Stop(0x1000008E).Name, "0x1000008E is 0x8E");
            t.Check(EventKnowledge.Stop(0x10000050).Name.Contains("0x10000050"), "other 0x1000xxxx codes are not folded");
            var w16 = EventSamples.Make(Day, "System", EventKnowledge.Whea, 16, 3, "A fatal hardware error has occurred.\r\nComponent: PCI Express Root Port");
            t.Check(EventKnowledge.IsFatalWhea(w16) && EventKnowledge.Explain(w16).Importance == Importance.Serious, "WHEA 16 is fatal");
            t.Check(EventKnowledge.Explain(w16).Advice.Contains("PCIe Gen 4"), "PCI Express errors get PCI Express advice");
            var w48 = EventSamples.Make(Day, "System", EventKnowledge.Whea, 48, 2, "A fatal memory error has occurred.");
            t.Equal("Fatal memory error", EventKnowledge.Explain(w48).Title, "WHEA 48 is a fatal memory error");
            var w19 = EventSamples.Make(Day, "System", EventKnowledge.Whea, 19, 3, "A corrected hardware error has occurred.\r\ncomponent: Processor Core");
            t.Equal("Corrected hardware error in the processor", EventKnowledge.Explain(w19).Title, "corrected errors name the component (any case)");
            t.Equal(Importance.WorthALook, EventKnowledge.Explain(EventSamples.Make(Day, "System", "disk", 157, 3, "Disk 1 has been surprise removed.")).Importance, "a drive that disappears is worth a look");
            t.Equal(Importance.ForYourInformation, EventKnowledge.Explain(EventSamples.Make(Day, "System", "disk", 15, 3, "The device is not ready.")).Importance, "a drive not ready yet is only information");
            var d154 = EventAnalyzer.Analyze(new List<LogEvent> { EventSamples.Make(Day.AddHours(1), "System", "disk", 154, 2, "The IO operation failed due to a hardware error.") }, Day, Day.AddDays(1));
            t.Equal(Importance.WorthALook, d154.Incidents.Single().Importance, "a single hardware read error is not downgraded");
            t.Equal(Importance.ForYourInformation, EventKnowledge.Explain(EventSamples.Make(Day, "System", EventKnowledge.Dcom, 10010, 2, "The server did not register with DCOM within the required timeout.")).Importance, "DCOM 10010 is not called harmless");
            var kg5 = EventAnalyzer.Analyze(new List<LogEvent> { EventSamples.Make(Day.AddHours(1), "System", EventKnowledge.KernelGeneral, 5, 3, "{Registry Hive Recovered}") }, Day, Day.AddDays(1));
            t.Check(kg5.Incidents.Any(i => i.Kind == "other" && i.Importance == Importance.WorthALook), "a repaired registry file is worth a look");
            t.Check(EventKnowledge.Explain(EventSamples.Make(Day, "System", "Realtek8125", 27, 3, "Netzwerkverbindung getrennt.")).Known == false, "unknown drivers' id 27 needs the English text");
            t.Equal("The network link went down", EventKnowledge.Explain(EventSamples.Make(Day, "System", "e2fnexpress", 27, 3, "Netzwerkverbindung getrennt.")).Title, "Intel id 27 works in any language");
            var thermal = EventAnalyzer.Analyze(new List<LogEvent> { EventSamples.Make(Day.AddHours(1), "System", EventKnowledge.KernelPower, 86, 1, "The system was shut down due to a critical thermal event.") }, Day, Day.AddDays(1));
            t.Check(thermal.Incidents.Any(i => i.Kind == "thermal" && i.Importance == Importance.Serious), "overheating is serious");
            t.Equal("0x80073D02", EventKnowledge.UpdateError(EventSamples.UpdateFailed(Day, "X")), "update error from its data field");
        }

        static void FactsInAdvice(T t)
        {
            var facts = new PcFacts { Board = "ASUS ROG CROSSHAIR X870E HERO", BiosVersion = "1715", BiosDate = new DateTime(2025, 9, 19), MemoryModules = 2, MemoryBytes = 2L * 64 * 1024 * 1024 * 1024, MemorySetMts = 6000, MemoryStandardMts = 5600 };
            t.Equal("ASUS ROG CROSSHAIR X870E HERO, BIOS 1715 from 19 Sep 2025 (about 14 months old)", facts.BiosLine(new DateTime(2026, 11, 14)), "BIOS line");
            t.Check(facts.MemoryLine().Contains("set to 6,000 MT/s, faster than the modules' standard 5,600 MT/s"), "memory line (" + facts.MemoryLine() + ")");
            var a = EventAnalyzer.Analyze(LastNight(), Day.AddDays(-7), Day.AddHours(9), facts);
            var stuck = a.Incidents.First(i => i.Kind == "stuck-restart");
            t.Check(stuck.Steps.Any(s => s.Contains("BIOS 1715")) && stuck.Steps.Any(s => s.Contains("EXPO or XMP") && s.Contains("6,000")), "the advice uses this PC's facts");
            t.Check(stuck.Steps.Any(s => s.StartsWith("Windows Update chose the time of this restart.") && s.Contains("Ask me before installing updates")), "a Windows Update restart points at the ask-first tweak");
            var legacy = new PcFacts { UpdateMode = 4, AskNotToRestart = true };
            t.Check(EventAnalyzer.UpdateRestartAdvice(legacy).Contains("does not always do as asked"), "with the legacy no-restart policy on, the advice says Windows ignored it");
            var asking = new PcFacts { UpdateMode = 3 };
            t.Check(asking.AsksBeforeInstalling && EventAnalyzer.UpdateRestartAdvice(asking).StartsWith("\"Ask me before installing updates\" is on"), "with ask-first on, the advice is to restart right after installing");
            t.Check(EventAnalyzer.UpdateRestartAdvice(null).Contains("turn on \"Ask me before installing updates\""), "without facts, the advice recommends ask-first");
            var home = new PcFacts { IsHome = true, UpdateMode = 3 };
            t.Check(EventAnalyzer.UpdateRestartAdvice(home).StartsWith("Windows Home cannot be told to wait") && !EventAnalyzer.UpdateRestartAdvice(home).Contains("Tweak Bench"), "Windows Home gets advice it can use (the tweak does not exist there)");
            var plain = new PcFacts { MemoryModules = 2, MemoryBytes = 2L * 16 * 1024 * 1024 * 1024, MemorySetMts = 4800, MemoryStandardMts = 4800 };
            t.Check(!plain.MemoryAboveStandard && !plain.MemoryLine().Contains("faster"), "memory at its standard speed is not called overclocked");
        }

        static void Ordering(T t)
        {
            var list = new List<LogEvent> { EventSamples.DisplayReset(Day.AddHours(1)) };
            for (int i = 0; i < 3; i++) list.Add(EventSamples.AppCrash(Day.AddHours(5 + i), "Game.exe"));
            var a = EventAnalyzer.Analyze(list, Day, Day.AddDays(1));
            t.Equal("graphics", a.Incidents[0].Kind, "within 'worth a look', graphics comes before app crashes even when older");
        }

        static void Acknowledged(T t)
        {
            Func<int, DateTime, Incident> paging = (n, last) => new Incident { Kind = "disk", Title = "An error while Windows was swapping memory to disk (" + n + " times)", Time = Day, LastTime = last, Count = n };
            var first = paging(112, Day.AddDays(7).AddHours(4));
            t.Equal("disk|An error while Windows was swapping memory to disk", EventAcks.Key(first), "the key leaves out the count");
            t.Equal(EventAcks.Key(paging(3, Day)), EventAcks.Key(first), "same problem, same key, whatever the count");
            t.Equal("hardware|Fatal hardware errors", EventAcks.Key(new Incident { Kind = "hardware", Title = "Fatal hardware errors (5)" }), "a bare count in brackets is left out");
            t.Equal("update-failed|Store app update failed to install: Photos", EventAcks.Key(new Incident { Kind = "update-failed", Title = "Store app update failed to install: Photos (1,204 tries)" }), "tries with a thousands separator are left out");
            t.Check(EventAcks.Key(paging(1, Day)) != EventAcks.Key(new Incident { Kind = "other", Title = first.Title }), "the kind is part of the key");

            string file = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "TweakBench-acks-" + Guid.NewGuid().ToString("N") + ".json");
            try
            {
                var acks = EventAcks.Load(file);
                t.Check(!acks.IsAcknowledged(first), "nothing is acknowledged when there is no file");
                acks.Acknowledge(first, Day.AddDays(7).AddHours(9));
                t.Check(acks.IsAcknowledged(first), "acknowledged after Acknowledge");
                t.Check(acks.IsAcknowledged(paging(150, Day.AddDays(7).AddHours(4))), "still acknowledged on a later read with a different count and range");
                t.Check(!acks.IsAcknowledged(paging(113, Day.AddDays(7).AddHours(5))), "opens again when the problem happens after the acknowledgement");
                acks.Save(Day.AddDays(7).AddHours(9));

                var again = EventAcks.Load(file);
                t.Check(again.IsAcknowledged(first), "the acknowledgement survives a restart");
                again.Acknowledge(paging(5, Day.AddDays(1)), Day.AddDays(7).AddHours(10));
                t.Check(again.IsAcknowledged(first), "acknowledging an older card of the same problem does not take back a later one");
                again.Unacknowledge(first);
                t.Check(!again.IsAcknowledged(first), "Unacknowledge shows it again");
                again.Acknowledge(first);
                again.Save(Day.AddDays(7).AddHours(9) + EventAcks.KeepFor + TimeSpan.FromDays(1));
                t.Equal(0, EventAcks.Load(file).Count, "old acknowledgements are dropped when saving");

                System.IO.File.WriteAllText(file, "not json");
                t.Equal(0, EventAcks.Load(file).Count, "an unreadable file means nothing acknowledged");
            }
            finally
            {
                foreach (string f in new[] { file, file + ".previous", file + ".tmp" }) try { System.IO.File.Delete(f); } catch (Exception) { }
            }
        }

        static void ReportEventsNewestFirst(T t)
        {
            var list = new List<LogEvent>();
            for (int i = 0; i < 3; i++) list.Add(EventSamples.DisplayReset(Day.AddHours(1 + i)));
            var a = EventAnalyzer.Analyze(list, Day, Day.AddDays(1));
            string report = EventReport.Text(a);
            int newest = report.IndexOf(Day.AddHours(3).ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);
            int oldest = report.IndexOf(Day.AddHours(1).ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);
            t.Check(newest >= 0 && oldest > newest, "the report lists a problem's events newest first");
        }

        static readonly DateTime Day = new DateTime(2026, 11, 14);

        static void Explanations(T t)
        {
            var dcom = EventKnowledge.Explain(EventSamples.Dcom(Day));
            t.Equal(Importance.UsuallyHarmless, dcom.Importance, "DCOM 10016 is usually harmless");
            var k41 = EventKnowledge.Explain(EventSamples.Kp41(Day));
            t.Equal(Importance.Serious, k41.Importance, "Kernel-Power 41 is serious");
            t.Check(k41.Title.Contains("without shutting down"), "41 without bug check says it stopped without shutting down");
            t.Check(EventKnowledge.Explain(EventSamples.Kp41(Day, 0x4E)).Title.Contains("blue screen"), "41 with a bug check mentions the blue screen");
            var crash = EventKnowledge.Explain(EventSamples.AppCrash(Day, "OpenRGB.exe"));
            t.Equal("OpenRGB.exe crashed", crash.Title, "app crash title names the app");
            t.Equal("The OpenRGB service crashed", EventKnowledge.Explain(EventSamples.ServiceCrash(Day, "OpenRGB")).Title, "service crash title");
            var unknown = EventKnowledge.Explain(EventSamples.Unknown(Day));
            t.Check(!unknown.Known && unknown.Importance == Importance.NotExplained, "unknown events are marked not explained");
            t.Equal("The Contoso widget driver could not find its configuration.", unknown.Title, "unknown event title is Windows' first line");
            var link = EventKnowledge.Explain(EventSamples.Make(Day, "System", "e2fnexpress", 27, 3, "Intel(R) Ethernet Controller I226-V\r\n Network link is disconnected."));
            t.Equal(EventKnowledge.TopicNetwork, link.Topic, "network link down is explained for any adapter driver");
            t.Equal("Windows Update", EventKnowledge.Requester(@"C:\WINDOWS\uus\AMD64\MoUsoCoreWorker.exe (PC)"), "MoUsoCoreWorker is Windows Update");
            t.Check(EventKnowledge.Requester(@"C:\WINDOWS\servicing\TrustedInstaller.exe (PC)").StartsWith("Windows Update"), "TrustedInstaller is Windows Update");
            t.Equal("you (from the Start menu)", EventKnowledge.Requester(@"C:\Windows\explorer.exe (PC)"), "Explorer is the user");
            t.Equal("tool.exe", EventKnowledge.Requester(@"C:\Apps\tool.exe (PC)"), "other programs by file name");
            var wer = EventSamples.Make(Day, "Application", EventKnowledge.Wer, 1001, 4, "Fault bucket , type 0\r\nEvent Name: LiveKernelEvent\r\nResponse: Not available\r\n\r\nProblem signature:\r\nP1: 141\r\nP2: ffffc30b");
            t.Check(EventKnowledge.IsGraphicsLiveKernel(wer), "LiveKernelEvent 141 is a graphics hiccup");
            t.Check(EventKnowledge.Explain(wer).Title.Contains("graphics card"), "LiveKernelEvent title mentions the graphics card");
        }

        static void StopCodes(T t)
        {
            t.Equal("PFN_LIST_CORRUPT", EventKnowledge.Stop(0x4E).Name, "0x4E name");
            t.Equal("memory", EventKnowledge.Stop(0x4E).Kind, "0x4E is a memory problem");
            t.Equal("SYSTEM_THREAD_EXCEPTION_NOT_HANDLED", EventKnowledge.Stop(0x1000007E).Name, "0x1000007E is the same as 0x7E");
            t.Check(EventKnowledge.Stop(0xABC).Name.Contains("0xABC"), "unknown codes keep their number");
            t.Equal("PFN_LIST_CORRUPT", EventKnowledge.StopCodeOf(EventSamples.BugCheck(Day, 0x4E)).Name, "stop code from BugCheck 1001");
            t.Equal("PFN_LIST_CORRUPT", EventKnowledge.StopCodeOf(EventSamples.Kp41(Day, 78)).Name, "stop code from Kernel-Power 41 (decimal)");
            t.Equal(0x10ul, EventKnowledge.Num("0x10"), "hex parsing");
            t.Equal(16ul, EventKnowledge.Num("16"), "decimal parsing");
        }

        static List<LogEvent> LastNight(long nextBootId = 129, bool lastBootGood = true)
        {
            DateTime r = Day.AddHours(2).AddMinutes(59);
            return new List<LogEvent>
            {
                EventSamples.Start(Day.AddDays(-1).AddHours(8)),
                EventSamples.BootStatus(Day.AddDays(-1).AddHours(8), 128),
                EventSamples.BootStatus(Day.AddHours(8).AddMinutes(36).AddSeconds(53), nextBootId, lastBootGood),
                EventSamples.RestartRequest(r, @"C:\WINDOWS\uus\AMD64\MoUsoCoreWorker.exe", "Operating System: Service pack (Planned)"),
                EventSamples.AppCrash(r.AddMinutes(1), "OpenRGB.exe"),
                EventSamples.ServiceCrash(r.AddMinutes(1), "OpenRGB"),
                EventSamples.Action(r.AddMinutes(1).AddSeconds(17)),
                EventSamples.Stop(r.AddMinutes(1).AddSeconds(20)),
                EventSamples.Start(Day.AddHours(8).AddMinutes(36).AddSeconds(53)),
            };
        }

        static void StuckRestart(T t)
        {
            var a = EventAnalyzer.Analyze(LastNight(), Day.AddDays(-7), Day.AddHours(9));
            var stuck = a.Incidents.FirstOrDefault(i => i.Kind == "stuck-restart");
            t.Check(stuck != null, "a restart that took 5.5 hours is found");
            if (stuck == null) return;
            t.Equal(Importance.Serious, stuck.Importance, "a restart stuck for hours is serious");
            t.Equal(stuck, a.Incidents[0], "the stuck restart comes first");
            t.Check(stuck.WhatHappened.Contains("Windows Update"), "it says Windows Update asked for the restart");
            t.Check(stuck.WhatHappened.Contains("5 hours 36 minutes"), "it says how long the PC was gone (" + stuck.WhatHappened + ")");
            t.Check(stuck.LikelyCause.Contains("BIOS"), "the cause points at the PC's own start-up");
            t.Check(stuck.WhatHappened.Contains("it has no record of starting in between"), "a start-up number one higher means no start was recorded in between (" + stuck.WhatHappened + ")");
            t.Check(stuck.LikelyCause.StartsWith("Windows cannot see anything after its last shutdown message, so this is a best guess."), "the cause says it is a best guess");
            t.Check(stuck.LikelyCause.Contains("stalled between Windows closing and Windows starting") && stuck.LikelyCause.Contains("hand-off from shutdown to restart") && stuck.LikelyCause.Contains("BIOS/UEFI"),
                "the cause names both places the PC can stall (" + stuck.LikelyCause + ")");
            t.Check(stuck.Evidence.Count >= 4, "the evidence lists the request, the shutdown, the start and the start-up record");
            t.Equal(129L, a.Starts.First().BootId ?? 0, "the start-up counter is kept");

            var attempts = EventAnalyzer.Analyze(LastNight(131), Day.AddDays(-7), Day.AddHours(9)).Incidents.First(i => i.Kind == "stuck-restart");
            t.Check(attempts.WhatHappened.Contains("2 attempts to start in between"), "missing start-up numbers are counted as attempts (" + attempts.WhatHappened + ")");
            var failedBoot = EventAnalyzer.Analyze(LastNight(129, false), Day.AddDays(-7), Day.AddHours(9)).Incidents.First(i => i.Kind == "stuck-restart");
            t.Check(failedBoot.LikelyCause.Contains("Working on updates"), "a start that did not finish points at Windows' own start-up");
            t.Check(a.Headline.StartsWith("Windows closed normally at ") && a.Headline.Contains("did not come back for 5 hours 36 minutes") && a.Headline.Contains("most likely"), "the headline answers what happened (" + a.Headline + ")");
            var start = a.Starts.First();
            t.Equal("restart", start.How, "the start record says it was a restart");
            t.Equal(stuck, start.Incident, "the start record links the incident");
            var app = a.Incidents.FirstOrDefault(i => i.Kind == "app");
            t.Check(app != null && app.Importance == Importance.ForYourInformation && app.WhatHappened.Contains("shutting down"), "an app crash during the restart is only for information");
            var service = a.Incidents.FirstOrDefault(i => i.Kind == "service");
            t.Check(service != null && service.Importance == Importance.ForYourInformation, "a service crash during the restart is only for information");

            // A normal restart: two minutes is no problem.
            var quick = new List<LogEvent> { EventSamples.RestartRequest(Day.AddHours(3), @"C:\Windows\explorer.exe", "Other (Planned)"), EventSamples.Action(Day.AddHours(3).AddSeconds(5)), EventSamples.Stop(Day.AddHours(3).AddSeconds(9)), EventSamples.Start(Day.AddHours(3).AddMinutes(2)) };
            var q = EventAnalyzer.Analyze(quick, Day, Day.AddHours(4));
            t.Equal(0, q.Incidents.Count(i => i.Kind.EndsWith("restart")), "a two-minute restart is not a problem");
            t.Check(q.Starts[0].Description.StartsWith("Restarted normally, asked by you"), "the start says who restarted (" + q.Starts[0].Description + ")");
            t.Equal(Importance.ForYourInformation, q.HeadlineImportance, "nothing wrong headline");
        }

        static void BlueScreen(T t)
        {
            DateTime c = Day.AddDays(-4).AddHours(9).AddMinutes(23);
            var events = new List<LogEvent>
            {
                EventSamples.Make(c.AddSeconds(-5), "System", "Microsoft-Windows-Kernel-General", 1, 4, "The system time has changed."),
                EventSamples.Start(c.AddMinutes(11)),
                EventSamples.Kp41(c.AddMinutes(11).AddSeconds(30), 78),
                EventSamples.BugCheck(c.AddMinutes(11).AddSeconds(55), 0x4E),
                EventSamples.Unexpected6008(c.AddMinutes(11).AddSeconds(56), c),
            };
            var a = EventAnalyzer.Analyze(events, Day.AddDays(-7), Day);
            var crash = a.Incidents.SingleOrDefault(i => i.Kind == "crash");
            t.Check(crash != null, "one blue screen incident (41, 1001 and 6008 are one crash)");
            if (crash == null) return;
            t.Equal("Blue screen crash: PFN_LIST_CORRUPT", crash.Title, "blue screen title");
            t.Check(crash.LikelyCause.Contains("RAM"), "PFN_LIST_CORRUPT points at memory");
            t.Check(crash.WhatHappened.Contains(c.ToString("h:mm tt")), "it uses the time from 6008 as the last sign of life");
            t.Check(crash.Steps.Any(s => s.Contains("Minidump")), "it names the crash dump");
            t.Check(crash.WhatHappened.Contains("so the crash happened in between") && !crash.WhatHappened.Contains("minutes later"), "a blue screen does not claim a recovery time it cannot know");
            t.Equal("crash", a.Starts[0].How, "the start record says crash");

            // A later stuck restart mentions the memory crash.
            var both = events.Concat(LastNight()).ToList();
            var b = EventAnalyzer.Analyze(both, Day.AddDays(-7), Day.AddHours(9));
            var stuck = b.Incidents.First(i => i.Kind == "stuck-restart");
            t.Check(stuck.LikelyCause.Contains("PFN_LIST_CORRUPT"), "the stuck restart links the earlier memory crash");
        }

        static void PowerButton(T t)
        {
            DateTime f = Day.AddHours(1);
            var events = new List<LogEvent>
            {
                EventSamples.Make(f, "System", "Microsoft-Windows-DNS-Client", 1014, 3, "Name resolution for the name example.com timed out."),
                EventSamples.Start(f.AddMinutes(40)),
                EventSamples.Kp41(f.AddMinutes(40).AddSeconds(20), 0, f.AddMinutes(38).ToUniversalTime().ToFileTimeUtc()),
            };
            var a = EventAnalyzer.Analyze(events, Day, Day.AddHours(2));
            var freeze = a.Incidents.SingleOrDefault(i => i.Kind == "freeze");
            t.Check(freeze != null, "a 41 with a power button time is a freeze");
            if (freeze == null) return;
            t.Check(freeze.WhatHappened.Contains("power button was held at " + f.AddMinutes(38).ToString("h:mm tt")), "it says when the power button was held (" + freeze.WhatHappened + ")");
            t.Check(freeze.WhatHappened.Contains(f.ToString("h:mm tt")), "the last sign of life is the last event before");

            var cut = new List<LogEvent> { EventSamples.Start(f), EventSamples.Kp41(f.AddSeconds(20)) };
            var c = EventAnalyzer.Analyze(cut, Day, Day.AddHours(2));
            t.Check(c.Incidents.Any(i => i.Kind == "power-loss" && i.Importance == Importance.Serious), "a 41 with no bug check and no power button is a stop without shutdown");
        }

        static void CleanShutdownIsNotAProblem(T t)
        {
            var events = new List<LogEvent>
            {
                EventSamples.RestartRequest(Day.AddHours(-2), @"C:\Windows\explorer.exe", "Other (Unplanned)", false),
                EventSamples.Action(Day.AddHours(-2).AddSeconds(4), false),
                EventSamples.Stop(Day.AddHours(-2).AddSeconds(8)),
                EventSamples.Start(Day.AddHours(8)),
            };
            var a = EventAnalyzer.Analyze(events, Day.AddDays(-1), Day.AddHours(9));
            t.Equal(0, a.Incidents.Count, "a PC that was shut down overnight has no problems");
            t.Equal("shutdown", a.Starts[0].How, "the start says it was shut down");
            t.Check(a.Starts[0].Description.Contains("Off for 9 hours 59 minutes"), "it says how long it was off (" + a.Starts[0].Description + ")");
        }

        static void Grouping(T t)
        {
            var events = new List<LogEvent>
            {
                EventSamples.DisplayReset(Day.AddHours(20)),
                EventSamples.DisplayReset(Day.AddHours(21)),
                EventSamples.AppCrash(Day.AddHours(12), "Game.exe"),
                EventSamples.AppCrash(Day.AddHours(13), "Game.exe"),
                EventSamples.AppCrash(Day.AddHours(13).AddMinutes(30), "Game.exe"),
                EventSamples.AppCrash(Day.AddHours(14), "Other.exe"),
                EventSamples.UpdateFailed(Day.AddHours(7), "Notepad"),
                EventSamples.UpdateFailed(Day.AddHours(8), "Paint"),
                EventSamples.UpdateInstalled(Day.AddHours(9), "Paint"),
                EventSamples.Dcom(Day.AddHours(10)),
            };
            var a = EventAnalyzer.Analyze(events, Day, Day.AddDays(1));
            var gfx = a.Incidents.Where(i => i.Kind == "graphics").ToList();
            t.Equal(1, gfx.Count, "graphics resets are one incident");
            if (gfx.Count == 1) t.Equal("The graphics card stopped responding (2 times)", gfx[0].Title, "graphics title counts resets");
            t.Equal(2, a.Incidents.Count(i => i.Kind == "app"), "one app incident per app");
            t.Check(a.Incidents.Any(i => i.Title == "Game.exe crashed (3 times)" && i.Importance == Importance.WorthALook), "repeated crashes are worth a look");
            t.Check(a.Incidents.Any(i => i.Title == "Other.exe crashed" && i.Importance == Importance.ForYourInformation && i.WhatHappened.StartsWith("Other.exe closed unexpectedly at ")), "a single crash is only for information, with its time");
            var failed = a.Incidents.Where(i => i.Kind == "update-failed").ToList();
            t.Equal(1, failed.Count, "an update that installed later is not reported as failed");
            if (failed.Count == 1) t.Check(failed[0].Title.Contains("Notepad") && failed[0].WhatHappened.Contains("0x80073D02"), "failed update names the update and error");
            t.Check(a.Incidents.All(i => i.Evidence.All(e => e.Provider != "Microsoft-Windows-DistributedCOM")), "harmless noise is not an incident");
            t.Equal(1, a.HarmlessCount, "harmless warnings are counted");
            t.Equal(Importance.WorthALook, a.HeadlineImportance, "worth-a-look headline");
        }

        static void DemoAndReport(T t)
        {
            DateTime now = Day.AddHours(9).AddMinutes(30);
            var events = EventSamples.Demo(now);
            var a = EventAnalyzer.Analyze(events, now.AddDays(-7), now);
            t.Check(a.Incidents.Any(i => i.Kind == "stuck-restart"), "demo has the stuck restart");
            t.Check(a.Incidents.Any(i => i.Kind == "crash"), "demo has the blue screen");
            t.Check(a.Incidents.Any(i => i.Kind == "graphics"), "demo has graphics resets");
            t.Check(a.Starts.Count >= 4, "demo has several starts");
            string report = EventReport.Text(a);
            t.Check(report.Contains("WHAT MATTERS") && report.Contains("START-UPS AND SHUTDOWNS"), "report has both sections");
            t.Check(report.Contains("The PC did not come back after a restart"), "report has the stuck restart");
            t.Check(report.Contains("Kernel-General 13"), "report lists the evidence events");
            int matters = report.IndexOf("WHAT MATTERS", StringComparison.Ordinal), smaller = report.IndexOf("SMALLER THINGS", StringComparison.Ordinal);
            t.Check(smaller > matters, "minor notes are in their own section after what matters");
            string minorPart = smaller > 0 ? report.Substring(smaller, report.IndexOf("START-UPS", StringComparison.Ordinal) - smaller) : "";
            t.Check(minorPart.Contains("- RGBControl.exe crashed") && !minorPart.Contains("What happened"), "minor notes are one line each (" + minorPart + ")");
            t.Check(report.IndexOf("RGBControl.exe crashed", StringComparison.Ordinal) > smaller, "a crash while Windows was closing apps is not under what matters");
        }

        static void QueryText(T t)
        {
            var since = new DateTime(2026, 11, 7, 12, 0, 0, DateTimeKind.Utc);
            t.Equal("*[System[TimeCreated[@SystemTime>='2026-11-07T12:00:00.000Z']]]", EventLogSource.XPath(since, true), "all-levels query");
            string q = EventLogSource.XPath(since, false, EventLogSource.KeyInformation);
            t.Check(q.Contains("(Level=1 or Level=2 or Level=3)"), "warnings and errors");
            t.Check(q.Contains("Provider[@Name='Microsoft-Windows-Kernel-General'] and (EventID=1 or EventID=12 or EventID=13)"), "start, stop and clock events are included");
            t.Check(q.Contains("Provider[@Name='User32'] and (EventID=1074"), "restart requests are included");
            t.Check(q.Contains("Provider[@Name='Windows Error Reporting'] and (EventID=1001)"), "Windows' problem reports (live kernel events) are included");
            t.Check(q.Contains("Provider[@Name='Microsoft-Windows-Kernel-Boot'] and (EventID=20 or EventID=27 or EventID=30)"), "start-up checks and firmware times are included");
        }

        static void XmlData(T t)
        {
            string xml = "<Event xmlns='http://schemas.microsoft.com/win/2004/08/events/event'><System/><EventData><Data Name='BugcheckCode'>78</Data><Data Name='PowerButtonTimestamp'>0</Data></EventData></Event>";
            var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            EventLogSource.ReadData(xml, d);
            t.Equal("78", d["BugcheckCode"], "named data");
            string xml2 = "<Event xmlns='http://schemas.microsoft.com/win/2004/08/events/event'><System/><EventData><Data>\u200e9:23:04 AM</Data><Data>\u200e11/\u200e10/\u200e2026</Data></EventData></Event>";
            var d2 = new Dictionary<string, string>();
            EventLogSource.ReadData(xml2, d2);
            t.Equal("9:23:04 AM", d2["0"], "unnamed data by position, direction marks removed");
            t.Equal("11/10/2026", d2["1"], "second unnamed field");
        }

        static void Formatting(T t)
        {
            t.Equal("5 hours 36 minutes", EventAnalyzer.Duration(TimeSpan.FromMinutes(336)), "hours and minutes");
            t.Equal("2 minutes", EventAnalyzer.Duration(TimeSpan.FromSeconds(125)), "minutes");
            t.Equal("1 day 3 hours", EventAnalyzer.Duration(TimeSpan.FromHours(27)), "days");
            var now = new DateTime(2026, 11, 14, 9, 0, 0);
            t.Check(EventAnalyzer.When(new DateTime(2026, 11, 14, 3, 0, 0), null, now).EndsWith(" today"), "today");
            t.Check(EventAnalyzer.When(new DateTime(2026, 11, 13, 3, 0, 0), null, now).EndsWith(" yesterday"), "yesterday");
            t.Check(EventAnalyzer.When(new DateTime(2026, 11, 10, 9, 23, 0), null, now).Contains(" on "), "older days say 'on'");
            t.Equal("line one", EventSamples.Make(now, "System", "x", 1, 4, "line one\r\nline two").FirstLine(), "first line");
        }
    }
}
