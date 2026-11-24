using System;
using System.Collections.Generic;
using System.Globalization;

namespace TweakBench.Tools
{
    /// <summary>Made-up events for demo mode, screenshots and tests. Nothing here reads the real logs.</summary>
    public static class EventSamples
    {
        static long record = 1000;

        public static LogEvent Make(DateTime time, string log, string provider, int id, int level, string message, params string[] data)
        {
            var e = new LogEvent { Time = time, Log = log, Provider = provider, Id = id, Level = level, Message = message, RecordId = record++ };
            for (int i = 0; i + 1 < data.Length; i += 2) e.Data[data[i]] = data[i + 1];
            return e;
        }

        public static LogEvent Start(DateTime t) { return Make(t, "System", EventKnowledge.KernelGeneral, 12, 4, "The operating system started at system time " + t.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture) + "."); }
        public static LogEvent Stop(DateTime t) { return Make(t, "System", EventKnowledge.KernelGeneral, 13, 4, "The operating system is shutting down at system time " + t.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture) + "."); }

        public static LogEvent BootStatus(DateTime t, long bootId, bool lastBootGood = true, bool lastShutdownGood = true)
        {
            string s = lastShutdownGood ? "true" : "false", b = lastBootGood ? "true" : "false";
            return Make(t, "System", EventKnowledge.KernelBoot, 20, 4, "The last shutdown's success status was " + s + ". The last boot's success status was " + b + ".",
                "LastShutdownGood", s, "LastBootGood", b, "LastBootId", bootId.ToString(CultureInfo.InvariantCulture), "BootStatusPolicy", "2");
        }

        public static LogEvent RestartRequest(DateTime t, string process, string reason, bool restart = true)
        {
            string type = restart ? "restart" : "power off";
            return Make(t, "System", "User32", 1074, 4,
                "The process " + process + " (PC) has initiated the " + type + " of computer PC on behalf of user NT AUTHORITY\\SYSTEM for the following reason: " + reason + "\r\n Reason Code: 0x80020010\r\n Shutdown Type: " + type + "\r\n Comment:",
                "param1", process + " (PC)", "param2", "PC", "param3", reason, "param4", "0x80020010", "param5", type, "param7", "NT AUTHORITY\\SYSTEM");
        }

        public static LogEvent Action(DateTime t, bool restart = true)
        {
            return Make(t, "System", EventKnowledge.KernelPower, 109, 4, "The kernel power manager has initiated a shutdown transition.\r\n\r\nAction: Power Action " + (restart ? "Reboot" : "Shutdown"),
                "ShutdownActionType", restart ? "5" : "6", "ShutdownEventCode", "0", "ShutdownReason", "5");
        }

        public static LogEvent Kp41(DateTime t, uint bugcheck = 0, long powerButtonFileTime = 0)
        {
            return Make(t, "System", EventKnowledge.KernelPower, 41, 1,
                "The system has rebooted without cleanly shutting down first. This error could be caused if the system stopped responding, crashed, or lost power unexpectedly.",
                "BugcheckCode", bugcheck.ToString(CultureInfo.InvariantCulture), "SleepInProgress", "0", "PowerButtonTimestamp", powerButtonFileTime.ToString(CultureInfo.InvariantCulture), "LongPowerButtonPressDetected", "false");
        }

        public static LogEvent BugCheck(DateTime t, uint code)
        {
            string p = "0x" + code.ToString("x8", CultureInfo.InvariantCulture) + " (0x0000000000000006, 0x0000000001308cb0, 0xffffa066839fd658, 0x0a000014dcd3f121)";
            return Make(t, "System", EventKnowledge.BugCheckProvider, 1001, 2,
                "The computer has rebooted from a bugcheck.  The bugcheck was: " + p + ". A dump was saved in: C:\\WINDOWS\\Minidump\\demo-01.dmp. Report Id: 00000000-0000-0000-0000-000000000000.",
                "param1", p, "param2", "C:\\WINDOWS\\Minidump\\demo-01.dmp");
        }

        /// <summary>EventLog 6008 as Windows writes it: empty text fields and the time as a local SYSTEMTIME in the binary data.</summary>
        public static LogEvent Unexpected6008(DateTime t, DateTime lastSign)
        {
            string time = lastSign.ToString("h:mm:ss tt", CultureInfo.CurrentCulture), date = lastSign.ToString("d", CultureInfo.CurrentCulture);
            Func<int, string> w = v => (v & 0xFF).ToString("X2", CultureInfo.InvariantCulture) + ((v >> 8) & 0xFF).ToString("X2", CultureInfo.InvariantCulture);
            string binary = w(lastSign.Year) + w(lastSign.Month) + w((int)lastSign.DayOfWeek) + w(lastSign.Day) + w(lastSign.Hour) + w(lastSign.Minute) + w(lastSign.Second) + w(lastSign.Millisecond);
            return Make(t, "System", "EventLog", 6008, 2, "The previous system shutdown at " + time + " on " + date + " was unexpected.", "0", "", "1", "", "Binary", binary + binary);
        }

        public static LogEvent Firmware(DateTime t, int milliseconds)
        {
            return Make(t, "System", EventKnowledge.KernelBoot, 30, 4, "The firmware reported boot metrics.",
                "ResetEndStart", "0", "LoadOSImageStart", milliseconds.ToString(CultureInfo.InvariantCulture), "StartOSImageStart", (milliseconds + 30).ToString(CultureInfo.InvariantCulture),
                "ExitBootServicesEntry", (milliseconds + 900).ToString(CultureInfo.InvariantCulture), "ExitBootServicesExit", (milliseconds + 910).ToString(CultureInfo.InvariantCulture));
        }

        public static LogEvent ClockChange(DateTime t, TimeSpan jump)
        {
            DateTime oldUtc = t.ToUniversalTime(), newUtc = oldUtc + jump;
            return Make(t, "System", EventKnowledge.KernelGeneral, 1, 4, "The system time has changed.",
                "NewTime", newUtc.ToString("o", CultureInfo.InvariantCulture), "OldTime", oldUtc.ToString("o", CultureInfo.InvariantCulture), "Reason", "2");
        }

        public static LogEvent LiveKernel(DateTime t, string code, string p2 = "0")
        {
            return Make(t, "Application", EventKnowledge.Wer, 1001, 4,
                "Fault bucket , type 0\r\nEvent Name: LiveKernelEvent\r\nResponse: Not available\r\nCab Id: 0\r\n\r\nProblem signature:\r\nP1: " + code + "\r\nP2: " + p2 + "\r\nP3: 0\r\nP4: 0");
        }

        /// <summary>Made-up facts for demo mode: a recent desktop board with memory above its standard speed.</summary>
        public static PcFacts DemoFacts()
        {
            return new PcFacts { Board = "Contoso X900 Pro", BiosVersion = "1402", BiosDate = new DateTime(2025, 6, 2), MemoryModules = 2, MemoryBytes = 2L * 32 * 1024 * 1024 * 1024, MemorySetMts = 6000, MemoryStandardMts = 4800 };
        }

        public static LogEvent AppCrash(DateTime t, string app, string module = "ntdll.dll")
        {
            return Make(t, "Application", "Application Error", 1000, 2,
                "Faulting application name: " + app + ", version: 1.0.0.0, time stamp: 0x68c720dc\r\nFaulting module name: " + module + ", version: 10.0.26100.1, time stamp: 0x5fd39a05\r\nException code: 0xc0000374",
                "AppName", app, "ModuleName", module);
        }

        public static LogEvent ServiceCrash(DateTime t, string service)
        {
            return Make(t, "System", EventKnowledge.Scm, 7034, 2, "The " + service + " service terminated unexpectedly.  It has done this 1 time(s).", "param1", service, "param2", "1");
        }

        public static LogEvent DisplayReset(DateTime t)
        {
            return Make(t, "System", "Display", 4101, 3, "Display driver nvlddmkm stopped responding and has successfully recovered.");
        }

        public static LogEvent Dcom(DateTime t)
        {
            return Make(t, "System", "Microsoft-Windows-DistributedCOM", 10016, 3,
                "The application-specific permission settings do not grant Local Activation permission for the COM Server application with CLSID {2593F8B9-4EAF-457C-B68A-50F6B8EA6B54} to the user NT AUTHORITY\\SYSTEM.");
        }

        public static LogEvent UpdateInstalled(DateTime t, string name)
        {
            return Make(t, "System", EventKnowledge.WindowsUpdate, 19, 4, "Installation Successful: Windows successfully installed the following update: " + name, "updateTitle", name);
        }

        public static LogEvent UpdateFailed(DateTime t, string name)
        {
            return Make(t, "System", EventKnowledge.WindowsUpdate, 20, 2, "Installation Failure: Windows failed to install the following update with error 0x80073D02: " + name, "updateTitle", name, "errorCode", "0x80073d02");
        }

        public static LogEvent Unknown(DateTime t)
        {
            return Make(t, "System", "Contoso-Driver", 501, 2, "The Contoso widget driver could not find its configuration.");
        }

        /// <summary>
        /// A week on a desktop PC: normal days, a Windows Update restart at 3 AM that did not come back for five and a half hours,
        /// a blue screen four days earlier, two graphics driver resets, an app crash and routine noise.
        /// </summary>
        public static List<LogEvent> Demo(DateTime now)
        {
            DateTime d = now.Date;
            var list = new List<LogEvent>();
            // Six days ago: a normal start.
            list.Add(Start(d.AddDays(-6).AddHours(7).AddMinutes(58)));
            list.Add(BootStatus(d.AddDays(-6).AddHours(7).AddMinutes(58), 126));
            list.Add(Firmware(d.AddDays(-6).AddHours(7).AddMinutes(58), 115243));
            list.Add(Dcom(d.AddDays(-6).AddHours(8).AddMinutes(3)));
            // Four days ago: a blue screen in the morning.
            DateTime crash = d.AddDays(-4).AddHours(9).AddMinutes(23);
            list.Add(Make(crash.AddSeconds(-2), "System", EventKnowledge.KernelGeneral, 1, 4, "The system time has changed."));
            list.Add(Start(crash.AddMinutes(11)));
            list.Add(BootStatus(crash.AddMinutes(11), 127, true, false));
            list.Add(Kp41(crash.AddMinutes(11).AddSeconds(30), 0x4E));
            list.Add(BugCheck(crash.AddMinutes(11).AddSeconds(55), 0x4E));
            list.Add(Unexpected6008(crash.AddMinutes(11).AddSeconds(56), crash));
            // Three days ago: the graphics driver reset twice while gaming; a Store update failed.
            list.Add(DisplayReset(d.AddDays(-3).AddHours(21).AddMinutes(14)));
            list.Add(DisplayReset(d.AddDays(-3).AddHours(21).AddMinutes(52)));
            list.Add(UpdateFailed(d.AddDays(-2).AddHours(7).AddMinutes(40), "9MSMLRH6LZF3-Microsoft.WindowsNotepad"));
            list.Add(AppCrash(d.AddDays(-2).AddHours(15).AddMinutes(5), "PhotoEditor.exe", "gpu_plugin.dll"));
            list.Add(Unknown(d.AddDays(-2).AddHours(15).AddMinutes(6)));
            list.Add(Dcom(d.AddDays(-1).AddHours(10)));
            // Last night: Windows Update restarted at 3 AM and the PC did not come back until it was turned off and on.
            DateTime restart = d.AddHours(2).AddMinutes(59);
            list.Add(RestartRequest(restart, @"C:\WINDOWS\uus\AMD64\MoUsoCoreWorker.exe", "Operating System: Service pack (Planned)"));
            list.Add(AppCrash(restart.AddMinutes(1), "RGBControl.exe"));
            list.Add(ServiceCrash(restart.AddMinutes(1), "RGBControl"));
            list.Add(Make(restart.AddMinutes(1).AddSeconds(10), "System", "EventLog", 6006, 4, "The Event log service was stopped."));
            list.Add(Action(restart.AddMinutes(1).AddSeconds(17)));
            list.Add(Stop(restart.AddMinutes(1).AddSeconds(20)));
            DateTime back = d.AddHours(8).AddMinutes(36).AddSeconds(53);
            list.Add(Start(back));
            list.Add(BootStatus(back, 128));
            list.Add(Firmware(back, 116905));
            list.Add(Make(back.AddSeconds(8), "System", "e2fnexpress", 27, 3, "Intel(R) Ethernet Controller I226-V\r\n Network link is disconnected."));
            list.Add(RestartRequest(back.AddMinutes(1), @"C:\WINDOWS\servicing\TrustedInstaller.exe", "Operating System: Upgrade (Planned)"));
            list.Add(Action(back.AddMinutes(1).AddSeconds(8)));
            list.Add(Stop(back.AddMinutes(1).AddSeconds(20)));
            list.Add(Start(back.AddMinutes(3).AddSeconds(41)));
            list.Add(BootStatus(back.AddMinutes(3).AddSeconds(41), 129));
            list.Add(Firmware(back.AddMinutes(3).AddSeconds(41), 128656));
            list.Add(UpdateInstalled(back.AddMinutes(6), "2026-11 Security Update (KB5132061) (26300.9974)"));
            list.Add(Dcom(back.AddMinutes(14)));
            list.RemoveAll(e => e.Time > now);
            return list;
        }
    }
}
