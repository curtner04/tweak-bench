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
        }
    }
}
