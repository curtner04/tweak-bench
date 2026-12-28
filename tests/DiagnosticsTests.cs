using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using TweakBench.Tools;

namespace TweakBench.Tests
{
    /// <summary>Tests for the diagnostic's judgements. Synthetic data; the only real work is a tiny memory and processor test in this process.</summary>
    public static class DiagnosticsTests
    {
        public static void Run(T t)
        {
            var g = Diagnostics.ParseSmi("0, NVIDIA GeForce RTX 3080 Ti Laptop GPU, 610.88, 87, 140.50, 99, 1500, 9000, 4, 4, 16, 16, Not Active, Not Active, Not Active, Active, Active\r\n");
            t.Equal(1, g.Count, "one card parsed");
            t.Equal(87.0, g[0].TempC, "temperature");
            t.Check(g[0].SwThermal && g[0].SwPower && !g[0].HwSlowdown, "slowdown flags");
            t.Equal(CheckStatus.Warning, Diagnostics.SensorCheck(g[0], true).Status, "hot under load is worth a look");
            g[0].HwSlowdown = true;
            t.Equal(CheckStatus.Problem, Diagnostics.SensorCheck(g[0], true).Status, "hardware slowdown is a problem");
            t.Equal(0, Diagnostics.ParseSmi("garbage").Count, "garbage ignored");

            t.Equal(79, Diagnostics.Xid("NVRM: Xid (PCI:0000:01:00): 79, pid=0, GPU has fallen off the bus."), "Xid parsed");
            t.Equal(0, Diagnostics.Xid("no code"), "no Xid");
            t.Check(Diagnostics.HardwareXid(79) && !Diagnostics.HardwareXid(13), "hardware Xid codes");

            t.Equal(null, Diagnostics.BatteryVerdict(0, 0, 0), "no battery");
            t.Equal(CheckStatus.Good, Diagnostics.BatteryVerdict(80000, 76000, 100).Status, "healthy battery");
            t.Equal(CheckStatus.Warning, Diagnostics.BatteryVerdict(80000, 50000, 400).Status, "worn battery");
            t.Equal(CheckStatus.Problem, Diagnostics.BatteryVerdict(80000, 30000, 900).Status, "badly worn battery");

            DateTime now = DateTime.Now, from = now.AddDays(-30);
            var events = new List<LogEvent>();
            for (int i = 0; i < 6; i++) events.Add(new LogEvent { Time = now.AddDays(-i - 1), Log = "System", Provider = "Display", Id = 4101, Level = 3, Message = "Display driver nvlddmkm stopped responding and has successfully recovered." });
            var checks = Diagnostics.LogChecks(events, from, now, new PcFacts(), 30);
            var gd = checks.First(c => c.Name == "Graphics driver errors");
            t.Equal(CheckStatus.Problem, gd.Status, "six resets in a month is a problem");
            var clean = Diagnostics.LogChecks(new List<LogEvent>(), from, now, new PcFacts(), 30);
            t.Check(clean.All(c => c.Status == CheckStatus.Good), "no events, all good");
            events.Add(new LogEvent { Time = now.AddHours(-2), Log = "System", Provider = "nvlddmkm", Id = 13, Level = 2, Message = "Xid 79, GPU has fallen off the bus" });
            t.Check(Diagnostics.LogChecks(events, from, now, new PcFacts(), 30).First(c => c.Name == "Graphics driver errors").Details.Any(d => d.StartsWith("Xid 79")), "Xid listed");

            int tested;
            t.Equal(0L, Diagnostics.PatternTest(128, CancellationToken.None, out tested), "memory pattern test passes");
            t.Equal(128, tested, "tested 128 MB");
            var cpu = Diagnostics.CpuStress(2, CancellationToken.None);
            t.Check(cpu.Units > 0 && cpu.Errors == 0, "processor work checks out");
            var bad = new Diagnostics.CpuResult { Units = 100, Errors = 1, Threads = 4 };
            t.Equal(CheckStatus.Problem, Diagnostics.CpuVerdict(new DiagCheck("Processor", "Load test"), bad, 30).Status, "wrong answers are a problem");

            var samples = new List<GpuSample>
            {
                new GpuSample { Index = 0, Name = "GPU", TempC = 70, Util = 99, ClockMhz = 1800, PcieGen = 4, PcieGenMax = 4, PcieWidth = 8, PcieWidthMax = 16 },
                new GpuSample { Index = 0, Name = "GPU", TempC = 75, Util = 99, ClockMhz = 1750, PcieGen = 4, PcieGenMax = 4, PcieWidth = 8, PcieWidthMax = 16 },
            };
            var w = Diagnostics.WatchVerdict(samples, -1, null, TimeSpan.FromMinutes(2), 0);
            t.Equal(CheckStatus.Warning, w[0].Status, "narrow link under load is worth a look");
            w = Diagnostics.WatchVerdict(samples, 40, "GPU is lost", TimeSpan.FromMinutes(2), 1);
            t.Check(w.Count(c => c.Status == CheckStatus.Problem) == 2, "lost card and resets are problems");
            var idle = Diagnostics.WatchVerdict(new List<GpuSample> { new GpuSample { Index = 0, Name = "GPU", TempC = 40, Util = 2 } }, -1, null, TimeSpan.FromMinutes(2), 0);
            t.Equal(CheckStatus.Info, idle[0].Status, "an idle watch says little");

            var r = new DiagReport { Started = now };
            r.Checks.Add(gd);
            t.Check(r.Headline.Contains("graphics card"), "headline names the area");
            t.Check(r.Text("x").Contains("[PROBLEM]"), "report text");

            Findings(t, now);
            Causes(t, now);
            Notes(t, now);
            Drivers(t);
            Deep(t, now);
            Graphics(t);
            Cards(t);
            Sound(t);
        }

        static LogEvent Limited(DateTime at) { return new LogEvent { Time = at, Log = "System", Provider = "Microsoft-Windows-Kernel-Processor-Power", Id = 37, Level = 3, Message = "The speed of a processor is being limited by system firmware." }; }

        static DiagCheck Slow(PowerState p, double start, double end)
        {
            return Diagnostics.CpuVerdict(new DiagCheck(Diagnostics.Processor, "Load test") { Id = "cpu.load", Part = DiagPart.Processor }, new Diagnostics.CpuResult { Units = 9, Threads = 20, StartPerf = start, EndPerf = end, MinPerf = end, Power = p }, 30);
        }

        static void Findings(T t, DateTime now)
        {
            // 20 threads log one event each per slowdown: 6 slowdowns, not 120.
            var events = new List<LogEvent>();
            for (int i = 0; i < 6; i++) for (int k = 0; k < 20; k++) events.Add(Limited(now.AddDays(-i - 1).AddMilliseconds(k * 20)));
            var logs = Diagnostics.LogChecks(events, now.AddDays(-30), now, new PcFacts(), 30);
            var slowed = logs.First(c => c.Id == "cpu.slowed");
            t.Check(slowed.Summary.Contains("6 times"), "one slowdown per burst: " + slowed.Summary);
            t.Equal(CheckStatus.Warning, slowed.Status, "six slowdowns are worth a look");
            t.Check(slowed.FromLogs && slowed.When(now).Contains("not this run's tests"), "older records say so");
            t.Check(slowed.When(now.AddDays(-20)).Contains("during this run"), "an event after the start is this run's");

            var r = new DiagReport { Started = now, IsPc = true };
            r.Checks.Add(slowed);
            r.Checks.Add(new DiagCheck(Diagnostics.Memory, "Memory test").Set(CheckStatus.Good, ""));
            t.Check(r.Headline.StartsWith("This run's tests found nothing wrong. Windows' records") && r.Headline.Contains("processor (slowed by firmware)"), "only older records: " + r.Headline);
            var load = Slow(new PowerState(), 62, 60);
            r.Checks.Add(load);
            t.Check(r.Headline.StartsWith("This run found something worth a look: processor (load test)."), "this run first: " + r.Headline);
            t.Check(ReferenceEquals(load, r.Findings[0]), "this run's finding leads the list");
            r.Checks.Add(new DiagCheck(Diagnostics.Memory, "Memory check") { Id = "x" }.Set(CheckStatus.Problem, "Bad"));
            t.Check(r.Headline.StartsWith("This run found a problem: memory (memory check). Worth a look: processor (load test)."), "problems and warnings are told apart: " + r.Headline);
            r.Checks.RemoveAt(r.Checks.Count - 1);
            slowed.Explained = true;
            t.Check(r.Findings.Count == 1 && r.Count(CheckStatus.Warning) == 1, "an explained event no longer counts");

            t.Check(load.SlowFromStart && load.Summary.Contains("60%"), "slow from the start is named");
            var fading = Slow(new PowerState(), 120, 75);
            t.Check(fading.Status == CheckStatus.Warning && !fading.SlowFromStart, "fading under load is told apart");
            t.Equal(CheckStatus.Good, Slow(new PowerState(), 130, 118).Status, "a small drop is fine");

            var again = new DiagReport { Started = now.AddMinutes(5), IsPc = true };
            again.Checks.Add(Slow(new PowerState(), 118, 115));
            r.Merge(again, DiagPart.Processor);
            var after = r.Checks.Single(c => c.Id == "cpu.load");
            t.Check(after.Status == CheckStatus.Good && after.When(now).Contains("Before: 60% of base speed. Now: 115% of base speed."), "testing again compares: " + after.When(now));
            t.Equal(3, r.Checks.Count, "the other results stay");
        }

        static DiagCause Of(DiagReport r, string check, string cause) { return r.Checks.First(c => c.Id == check).Causes.FirstOrDefault(k => k.Id == cause); }

        static void Causes(T t, DateTime now)
        {
            var plugged = new PowerState { HasBattery = true, PluggedIn = true, DrainMw = 0, Mode = PowerMode.Balanced };
            var r = new DiagReport { Started = now, IsPc = true };
            r.Checks.Add(Slow(plugged, 62, 60));
            var x = new DiagContext { Power = plugged, Maker = "Razer" };
            DiagCauses.Apply(r, x, null, now);
            t.Check(Of(r, "cpu.load", "battery").Measured, "plugged in rules out the battery");
            t.Check(!Of(r, "cpu.load", "charger").Measured, "a charger that keeps up is not proof");
            t.Equal("powermode", Of(r, "cpu.load", "power-mode").Actions.Single().Target, "the power mode can be switched there");
            t.Equal(0, Of(r, "cpu.load", "maker-mode").Actions.Count, "no button for an app that is not installed");
            t.Check(Of(r, "cpu.load", "maker-mode").How.Contains("Razer Synapse"), "the maker's app is named");
            t.Check(r.Checks[0].Causes.Last().Measured, "ruled-out causes come last");
            t.Check(r.Text("x").Contains("ruled out by the test"), "causes are in the copied report");

            r.Checks[0] = Slow(new PowerState { HasBattery = true, PluggedIn = false, Mode = PowerMode.BestPerformance }, 62, 60);
            DiagCauses.Apply(r, x, null, now);
            t.Check(Of(r, "cpu.load", "battery").Likely && Of(r, "cpu.load", "power-mode").Measured, "on battery, already at best performance");
            r.Checks[0] = Slow(new PowerState { HasBattery = true, PluggedIn = true, DrainMw = 9000 }, 62, 60);
            DiagCauses.Apply(r, x, null, now);
            t.Check(Of(r, "cpu.load", "charger").Likely, "draining while plugged in points to the charger");
            r.Checks[0] = Slow(new PowerState(), 62, 60);
            DiagCauses.Apply(r, new DiagContext(), null, now);
            t.Check(Of(r, "cpu.load", "battery") == null && Of(r, "cpu.load", "maker-mode") == null, "a desktop is not asked about batteries");
            r.Checks[0].Status = CheckStatus.Good;
            DiagCauses.Apply(r, x, null, now);
            t.Equal(0, r.Checks[0].Causes.Count, "nothing to explain when it is good");

            var sample = Diagnostics.Sample(now);
            t.Check(sample.Checks.Where(c => c.Matters && c.Id.StartsWith("log.")).All(c => c.Causes.Count > 0), "stops list their causes");
        }

        static void Notes(T t, DateTime now)
        {
            string file = System.IO.Path.Combine(t.TempFolder(), "diagnostics.json");
            var n = DiagNotes.Load(file, "PC-A");
            var r = new DiagReport { Started = now, IsPc = true };
            r.Checks.Add(Slow(new PowerState(), 62, 60));
            r.Checks.Add(new DiagCheck(Diagnostics.Stability, "Stops") { Id = "log.power-loss", FromLogs = true, LastSeen = now.AddDays(-6) }.Set(CheckStatus.Warning, "Stopped"));
            var x = new DiagContext();
            DiagCauses.Apply(r, x, n, now);
            t.Equal("", DiagCauses.Left(r.Checks[0]), "several causes open");
            n.SetRuledOut("cpu.load", "heat", true, now);
            n.SetExplained("log.power-loss", r.Checks[1].LastSeen);
            n.PowerModeBefore = PowerMode.Balanced;
            n.Save();

            n = DiagNotes.Load(file, "PC-A");
            DiagCauses.Apply(r, x, n, now);
            t.Check(!Of(r, "cpu.load", "heat").Open, "a tick is remembered");
            t.Check(DiagCauses.Left(r.Checks[0]).StartsWith("That leaves one: an undervolt"), "the last cause is named: " + DiagCauses.Left(r.Checks[0]));
            t.Check(r.Checks[1].Explained, "an explained stop is remembered");
            t.Check(n.PowerModeBefore == PowerMode.Balanced, "the earlier power mode is remembered");
            n.SetRuledOut("cpu.load", "limits", true, now);
            DiagCauses.Apply(r, x, n, now);
            t.Check(DiagCauses.Left(r.Checks[0]).StartsWith("Everything on this list is ruled out"), "nothing left");
            r.Checks[1].LastSeen = now.AddMinutes(-1);
            DiagCauses.Apply(r, x, n, now);
            t.Check(!r.Checks[1].Explained, "a newer stop counts again");
            t.Equal(null, n.RuledOutAt("cpu.load", "heat", now.AddDays(90)), "old answers are forgotten");
            t.Check(n.Forget("cpu.load") && n.RuledOutAt("cpu.load", "heat", now) == null, "a good result starts fresh");
            t.Check(!DiagNotes.Load(file, "PC-B").IsExplained("log.power-loss", now.AddDays(-6)), "answers from another PC are ignored");
            System.IO.File.WriteAllText(file, "not json");
            t.Equal(null, DiagNotes.Load(file, "PC-A").PowerModeBefore, "a damaged file is empty notes");
        }

        static void Deep(T t, DateTime now)
        {
            t.Equal(DeepTests.FftWork(), DeepTests.FftWork(), "the transform gives the same answer every time");
            var cores = new DeepTests.CoreResult { Tested = 32, SecondsEach = 5, Units = 9 };
            t.Equal(CheckStatus.Good, DeepTests.CoreVerdict(cores).Status, "every core right");
            cores.Errors[5] = 2; cores.Errors[4] = 1;
            var bad = DeepTests.CoreVerdict(cores);
            t.Check(bad.Status == CheckStatus.Problem && bad.Summary.Contains("thread 4 and 5"), "the unstable core is named: " + bad.Summary);
            t.Equal(12800L, DeepTests.ReserveMb(128000), "a tenth stays free");
            t.Equal(2048L, DeepTests.ReserveMb(8000), "at least 2 GB stays free");
            var m = DeepTests.MemoryTest(128, 0, CancellationToken.None);
            t.Check(m.Errors == 0 && (m.TestedMb == 0 || m.Rounds == 1), "one round over 128 MB");
            t.Equal(CheckStatus.Good, DeepTests.MemoryVerdict(new DiagCheck("Memory", "x"), new DeepTests.MemoryResult { TestedMb = 1024, Rounds = 2 }, 4096).Status, "clean memory");
            t.Equal(CheckStatus.Problem, DeepTests.MemoryVerdict(new DiagCheck("Memory", "x"), new DeepTests.MemoryResult { TestedMb = 1024, Rounds = 2, Errors = 1 }, 4096).Status, "one wrong value is a problem");
            t.Equal(CheckStatus.Skipped, DeepTests.MemoryVerdict(new DiagCheck("Memory", "x"), new DeepTests.MemoryResult(), 4096).Status, "no room, no result");
            using (var stop = new CancellationTokenSource()) { stop.Cancel(); t.Equal(0, DeepTests.MemoryTest(128, 9, stop.Token).Rounds, "Stop ends the memory test"); }

            var whea = new LogEvent { Time = now, Log = "System", Provider = "Microsoft-Windows-WHEA-Logger", Id = 19, Level = 3, Message = "A corrected hardware error has occurred." };
            var during = DeepTests.Noticed(new List<LogEvent> { whea }, now.AddMinutes(-5));
            t.Check(during.Status == CheckStatus.Problem && !during.FromLogs, "a corrected error during the test counts");
            t.Equal(null, DeepTests.Noticed(new List<LogEvent> { whea }, now.AddMinutes(5)), "older ones do not");

            var crashes = Enumerable.Range(1, 5).Select(i => new LogEvent { Time = now.AddDays(-i), Log = "Application", Provider = "Application Error", Id = 1000, Level = 2, Message = "Faulting application name: game.exe, version: 1.0" }).ToList();
            var apps = DeepTests.AppCrashes(crashes, 30);
            t.Check(apps.Status == CheckStatus.Warning && apps.Summary.StartsWith("game.exe crashed"), "a program that crashes often is named: " + apps.Summary);
            t.Equal(CheckStatus.Info, DeepTests.AppCrashes(crashes.Take(1).ToList(), 30).Status, "one crash is only information");
            t.Equal(CheckStatus.Good, DeepTests.FilesVerdict(new DiagCheck("w", "f"), "No component store corruption detected.").Status, "clean Windows files");
            t.Equal(CheckStatus.Warning, DeepTests.FilesVerdict(new DiagCheck("w", "f"), "The component store is repairable.").Status, "damaged Windows files");
            foreach (var p in DiagPreset.All) { var o = new DiagOptions(); p.Fill(o); t.Check(o.CpuSeconds > 0 && o.MemoryMb + o.MemorySeconds > 0, p.Name + " tests processor and memory"); }
        }

        static void Graphics(T t)
        {
            var none = new List<GpuSample>();
            var ok = new GpuTestResult { Name = "GPU", MathChecked = 1000000, MathFirst = 100, MathLast = 98, MathRate = 99, MemoryMb = 8192, MemoryRounds = 4, MemoryGbPerSecond = 200, Frames = 100, FramesChecked = 10, Fps = 300, FpsFirst = 300, FpsLast = 299 };
            var v = GpuTest.Verdict(ok, none, null);
            t.Check(v.Count == 2 && v[0].Status == CheckStatus.Good && v[1].Status == CheckStatus.Info, "a healthy card and its benchmark");
            v = GpuTest.Verdict(ok, none, new GpuScore { Fps = 500, Math = 99, Memory = 200 });
            t.Check(v[1].Status == CheckStatus.Warning && v[1].Summary.Contains("40% slower"), "much slower than last time: " + v[1].Summary);
            t.Equal(CheckStatus.Info, GpuTest.Verdict(ok, none, new GpuScore { Fps = 320 })[1].Status, "a small difference is normal");
            ok.MathLast = 60;
            t.Equal("slow", GpuTest.Verdict(ok, none, null)[0].Kind, "fading speed");
            ok.MathLast = 98; ok.MemoryErrors = 3;
            v = GpuTest.Verdict(ok, none, null);
            t.Check(v[0].Status == CheckStatus.Problem && v[0].Kind == "memory", "wrong video memory values");
            ok.WrongPixels = 1;
            t.Equal("errors", GpuTest.Verdict(ok, none, null)[0].Kind, "wrong pixels");
            t.Equal("hot", GpuTest.Verdict(new GpuTestResult { Name = "GPU", Fps = 1 }, new List<GpuSample> { new GpuSample { TempC = 93, Util = 99 } }, null)[0].Kind, "very hot");
            v = GpuTest.Verdict(new GpuTestResult { Name = "GPU", Lost = "It hung." }, none, null);
            t.Check(v.Count == 1 && v[0].Status == CheckStatus.Problem, "a lost card has no benchmark");
            t.Equal(CheckStatus.Skipped, GpuTest.Verdict(new GpuTestResult { Name = "GPU", Skipped = "No DirectX 11." }, none, null)[0].Status, "an old card is skipped");
            var r = new DiagReport { IsPc = true };
            r.Checks.AddRange(v);
            DiagCauses.Apply(r, new DiagContext { GraphicsNames = { "NVIDIA X" } }, null, DateTime.Now);
            t.Check(Of(r, "gpu.load", "graphics-driver").Actions.Any(a => a.Target.Contains("nvidia.com")), "a failing card lists its causes");
        }

        static void Cards(T t)
        {
            Func<int, string, string, GpuAdapter> card = (i, n, m) => new GpuAdapter { Index = i, Name = n, Model = m };
            var listed = new List<GpuAdapter> { card(0, "GPU A", "1"), card(1, "GPU B", "2"), card(3, "GPU A", "1") };
            t.Equal("0,1", string.Join(",", GpuTest.Distinct(listed, new List<string> { "GPU A", "GPU B" }).Select(a => a.Index)), "a card listed twice is tested once");
            t.Equal(3, GpuTest.Distinct(listed, new List<string> { "GPU A", "GPU B", "GPU A" }).Count, "two identical cards are both tested");
            t.Equal(3, GpuTest.Distinct(listed, new List<string>()).Count, "an unreadable device list drops nothing");
        }

        static void Sound(T t)
        {
            const int rate = 48000;
            var s = new float[rate];
            for (int i = 0; i < s.Length; i++) s[i] = (float)(0.1 * Math.Sin(2 * Math.PI * 440 * i / rate));
            double at = AudioTest.ToneLevel(s, 0, s.Length, 440, rate), off = AudioTest.ToneLevel(s, 0, s.Length, 570, rate);
            t.Check(Math.Abs(at - 0.1) < 0.005 && off < 0.001, "a tone is measured at its pitch only: " + at + ", " + off);
            t.Equal(0.0, AudioTest.ToneLevel(new float[10], 0, 10, 440, rate), "too short to judge");
            t.Check(Math.Abs(AudioTest.Loudest(s, 0, s.Length, rate) - 0.0707) < 0.002, "loudness");
            t.Equal(8, AudioTest.ChannelNames(8).Length, "eight speakers");

            Func<Heard, Heard, AudioResult> make = (l, r) =>
            {
                var a = new AudioResult { Output = "Speakers", Outputs = { "Speakers" }, Input = "Mic", Inputs = { "Mic" }, Volume = 0.5, Voice = 0.05, Floor = 0.001 };
                a.Channels.Add(new AudioChannel { Name = "Left", Sent = 0.1, Picked = 0.01, Quiet = 0.0001, Heard = l });
                a.Channels.Add(new AudioChannel { Name = "Right", Sent = 0.1, Picked = 0.01, Quiet = 0.0001, Heard = r });
                return a;
            };
            Func<AudioResult, string, DiagCheck> one = (a, id) => AudioTest.Verdict(a).First(c => c.Id == id);
            t.Check(AudioTest.Verdict(make(Heard.Clear, Heard.Clear)).All(c => c.Status == CheckStatus.Good), "everything heard");
            t.Check(one(make(Heard.Clear, Heard.Nothing), "sound.output").Summary.Contains("right"), "the silent speaker is named");
            t.Equal("distorted", one(make(Heard.Distorted, Heard.Clear), "sound.output").Kind, "distortion");
            var q = make(Heard.NotAsked, Heard.NotAsked); q.Channels[1].Picked = 0;
            t.Equal(CheckStatus.Info, one(q, "sound.output").Status, "not hearing it with the microphone proves nothing (headphones)");
            q = make(Heard.Clear, Heard.Clear); q.Channels[0].Sent = 0;
            t.Equal("lost", one(q, "sound.windows").Kind, "a tone Windows lost");
            q = make(Heard.Clear, Heard.Clear); q.MicSilent = true; q.Voice = 0;
            t.Equal("silent", one(q, "sound.microphone").Kind, "a dead microphone");
            q = make(Heard.Clear, Heard.Clear); q.MicBlocked = true;
            t.Equal("blocked", one(q, "sound.microphone").Kind, "privacy settings block it");
            q = new AudioResult { StoppedServices = { "Windows Audio" } };
            t.Check(AudioTest.Verdict(q)[0].Status == CheckStatus.Problem && AudioTest.Verdict(q).Count == 2, "a stopped service");
        }

        static void Drivers(T t)
        {
            const string id = "0f8fad5b-d9cb-469f-a165-70867728950e";
            var offers = DriverFinder.Parse("[{\"UpdateId\":\"" + id + "\",\"Title\":\"Maker - System - 1.0\",\"HardwareId\":\"usb\\\\vid_1532&pid_0001\",\"Date\":\"2026-01-02\"},{\"UpdateId\":\"' ; bad\",\"Title\":\"x\",\"HardwareId\":\"y\"}]");
            t.Equal(1, offers.Count, "an offer without a real id is dropped");
            t.Equal(1, DriverFinder.For(offers, new[] { @"USB\VID_1532&PID_0001&REV_0100", @"USB\VID_1532&PID_0001" }).Count, "matched by hardware id");
            t.Equal(0, DriverFinder.For(offers, new[] { @"PCI\OTHER" }).Count, "other devices' drivers are not offered");
            t.Equal(0, DriverFinder.Parse("[]").Count, "no offers");
            t.Check(DriverFinder.InstallScript(id).Contains("UpdateID='" + id + "'"), "installs that update only");
            t.Throws<FormatException>(() => DriverFinder.InstallScript("' or 1=1"), "only an id reaches the elevated script");
            t.Check(Diagnostics.IsRazer("RzVirt_01", new string[0]) && Diagnostics.IsRazer("Mouse", new[] { @"USB\VID_1532&PID_0001" }) && !Diagnostics.IsRazer("Realtek", new string[0]), "Razer parts are recognised");
            t.Equal("https://mysupport.razer.com/", MakerHelp.Support("Razer CH580"), "support page by maker");
            t.Equal(null, MakerHelp.Support("System manufacturer"), "unknown makers have none");
        }
    }
}
