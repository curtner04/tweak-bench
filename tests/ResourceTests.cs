using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using TweakBench.Core;
using TweakBench.Tools;

namespace TweakBench.Tests
{
    /// <summary>What's using my PC: grouping processes into apps, GPU counters, the record format, the recordings' files, the timeline and the advice.</summary>
    public static class ResourceTests
    {
        public static void Run(T t)
        {
            Counters(t);
            Names(t);
            Grouping(t);
            Records(t);
            Files(t);
            Timeline(t);
            Advice(t);
            Power(t);
            LivePc(t);
            Ending(t);
        }

        static KeyValuePair<string, double> KV(string k, double v) { return new KeyValuePair<string, double>(k, v); }

        static void Counters(T t)
        {
            int pid; string luid, engine;
            t.Check(GpuCounters.ParseEngine("pid_3048_luid_0x00000000_0x000190A9_phys_0_eng_3_engtype_VideoDecode", out pid, out luid, out engine), "engine instance parsed");
            t.Equal(3048, pid, "pid");
            t.Equal("0x00000000_0x000190a9", luid, "luid lower-cased");
            t.Equal("0_3", engine, "physical adapter and engine");
            t.Check(!GpuCounters.ParseEngine("_Total", out pid, out luid, out engine), "other names refused");

            var items = new List<KeyValuePair<string, double>>
            {
                KV("pid_10_luid_0x00000000_0x0000aaaa_phys_0_eng_0_engtype_3D", 40),
                KV("pid_10_luid_0x00000000_0x0000aaaa_phys_0_eng_0_engtype_3D", 30),      // a second instance on the same engine adds up
                KV("pid_10_luid_0x00000000_0x0000aaaa_phys_0_eng_3_engtype_VideoDecode", 50),
                KV("pid_10_luid_0x00000000_0x0000bbbb_phys_0_eng_0_engtype_3D", 5),
                KV("pid_20_luid_0x00000000_0x0000aaaa_phys_0_eng_0_engtype_3D", 25),
                KV("pid_30_luid_0x00000000_0x0000aaaa_phys_0_eng_1_engtype_Copy", 0),
            };
            var byPid = GpuCounters.ByPid(items);
            t.Equal(70.0, byPid[10]["0x00000000_0x0000aaaa"], "busiest engine of a process on a card (3D 40 + 30, not 3D + decode)");
            t.Equal(5.0, byPid[10]["0x00000000_0x0000bbbb"], "the other card separately");
            t.Check(!byPid.ContainsKey(30), "idle engines left out");
            var byAdapter = GpuCounters.ByAdapter(items);
            t.Equal(95.0, byAdapter["0x00000000_0x0000aaaa"], "card load: the busiest engine with all processes added");
            var over = GpuCounters.ByAdapter(new[] { KV("pid_1_luid_0x0_0x1_phys_0_eng_0_engtype_3D", 80), KV("pid_2_luid_0x0_0x1_phys_0_eng_0_engtype_3D", 70) });
            t.Equal(100.0, over["0x0_0x1"], "a card's load stops at 100");
            var mem = GpuCounters.MemoryByPid(new[] { KV("pid_60204_luid_0x00000000_0x028fdb9c_phys_0", 2e9), KV("pid_60204_luid_0x00000000_0x02870444_phys_0", 1e9), KV("junk", 5) });
            t.Equal(3000000000L, mem[60204], "video memory added up over cards");
            var real = GpuCounters.Smaller(
                new List<KeyValuePair<string, double>> { KV("pid_7_luid_0x0_0xA_phys_0", 5701227823104), KV("pid_7_luid_0x0_0xB_phys_0", 1e8), KV("pid_8_luid_0x0_0xA_phys_0", 3e9) },
                new List<KeyValuePair<string, double>> { KV("pid_7_luid_0x0_0xa_phys_0", 229326848), KV("pid_7_luid_0x0_0xb_phys_0", 7e8), KV("pid_9_luid_0x0_0xa_phys_0", 5) });
            var realMem = GpuCounters.MemoryByPid(real);
            t.Equal(329326848L, realMem[7], "a runaway counter gives way to what is on the card; built-in graphics keeps its dedicated part");
            t.Equal(3000000000L, realMem[8], "a process with one counter keeps it");
            t.Check(!realMem.ContainsKey(9), "only processes with dedicated memory");
            t.Equal("0x00000000_0x000190a9", GpuAdapters.Luid(0, 0x190a9), "DXGI LUID written like the counters");
        }

        static void Names(T t)
        {
            t.Equal("vortex", ResourceNames.Key("Vortex.exe"), "key");
            t.Equal("memory compression", ResourceNames.Key("Memory Compression"), "key without .exe");
            t.Equal("RTX 5090", ResourceNames.ShortGpu("NVIDIA GeForce RTX 5090"), "short NVIDIA name");
            t.Equal("Radeon Graphics", ResourceNames.ShortGpu("AMD Radeon(TM) Graphics"), "short AMD name");
            t.Equal("UHD Graphics 770", ResourceNames.ShortGpu("Intel(R) UHD Graphics 770"), "short Intel name");
            t.Equal("Sample Browser", ResourceNames.Pick("Vortex.exe", "Sample Browser", "Sample Browser"), "the program's own description");
            t.Equal("Chrome", ResourceNames.Pick("chrome.exe", "Google Chrome", "Google Chrome"), "known names first");
            t.Equal("Windows services", ResourceNames.Pick("svchost.exe", "Host Process for Windows Services", null), "svchost");
            t.Equal("Slack", ResourceNames.Pick("slack.exe", "Electron", "Slack"), "Electron's generic description skipped");
            t.Equal("mytool", ResourceNames.Pick("mytool.exe", "", null), "no description: the image name");
            t.Check(ResourceNames.CannotEnd("csrss", false) != null && ResourceNames.CannotEnd("svchost", false) != null && ResourceNames.CannotEnd("explorer", false) != null, "Windows' own processes are never offered");
            t.Check(ResourceNames.CannotEnd("vortex", true) != null, "Tweak Bench itself is not offered");
            t.Check(ResourceNames.CannotEnd("vortex", false) == null && ResourceNames.CannotEnd("unrealeditor", false) == null, "apps can be ended");
        }

        static ProcInfo P(int pid, int parent, string image, long cpu, long mem, long created = 1000) { return new ProcInfo { Pid = pid, ParentPid = parent, Image = image, CpuTime = cpu, Memory = mem, CreateTime = created }; }

        static void Grouping(T t)
        {
            DateTime now = new DateTime(2026, 12, 7, 15, 2, 0);
            long f = Stopwatch.Frequency;
            var prev = new ProcSnapshot { Time = now.AddSeconds(-2), Clock = 10 * f, IdleTime = 0 };
            var cur = new ProcSnapshot { Time = now, Clock = 12 * f, IdleTime = 6 * 10000000L };      // 4 cores x 2 s = 8 s; 6 s idle = 25% busy
            prev.Procs.AddRange(new[] { P(100, 1, "Vortex.exe", 0, 0), P(101, 100, "Vortex.exe", 0, 0), P(200, 1, "Teams.exe", 0, 0), P(201, 200, "msedgewebview2.exe", 0, 0), P(300, 1, "UnrealEditor.exe", 0, 0) });
            cur.Procs.AddRange(new[]
            {
                P(100, 1, "Vortex.exe", 20000000, 1L << 30),                 // 2 s of one core of 4 over 2 s = 25%
                P(101, 100, "Vortex.exe", 10000000, 1L << 30),               // 12.5%
                P(102, 100, "Vortex.exe", 4000000, 1L << 29, new DateTime(2026, 12, 7, 15, 1, 59, DateTimeKind.Local).ToUniversalTime().ToFileTimeUtc()),  // new since the last read: all of it counts (5%)
                P(200, 1, "Teams.exe", 2000000, 1L << 28),
                P(201, 200, "msedgewebview2.exe", 6000000, 1L << 28),       // counts for Teams
                P(202, 999, "msedgewebview2.exe", 0, 1L << 20),             // parent gone: stays WebView2
                P(300, 1, "UnrealEditor.exe", 8000000, 1L << 32),
            });
            var gpu = new Dictionary<int, Dictionary<string, double>> { { 300, new Dictionary<string, double> { { "0x0_0xb", 97 }, { "0x0_0xa", 3 } } } };
            var vram = new Dictionary<int, long> { { 300, 7L << 30 } };
            var adapters = new Dictionary<string, string> { { "0x0_0xa", "NVIDIA GeForce RTX 5090" }, { "0x0_0xb", "NVIDIA GeForce RTX 3070" } };
            var apps = ResourceNames.Group(prev, cur, 4, gpu, vram, adapters, p => ResourceNames.Pick(p.Image, p.Image == "Vortex.exe" ? "Sample Browser" : null, null)).ToDictionary(a => a.Key);
            t.Check(apps.ContainsKey("vortex") && apps["vortex"].Processes == 3, "a browser's processes are one app");
            t.Equal("Sample Browser", apps["vortex"].Name, "friendly name");
            t.Check(Math.Abs(apps["vortex"].Cpu - 42.5) < 0.01, "processor share over the interval, new processes included (" + apps["vortex"].Cpu + ")");
            t.Equal((2L << 30) + (1L << 29), apps["vortex"].Memory, "memory added up");
            t.Check(apps.ContainsKey("teams") && apps["teams"].Processes == 2 && Math.Abs(apps["teams"].Cpu - 10) < 0.01, "WebView2 counts for the app that started it");
            t.Check(apps.ContainsKey("msedgewebview2") && apps["msedgewebview2"].Processes == 1, "an orphaned WebView2 stays itself");
            t.Equal(97.0, apps["unrealeditor"].Gpu, "graphics: the busiest card");
            t.Equal("RTX 3070", apps["unrealeditor"].GpuCard, "on which card");
            t.Equal(7L << 30, apps["unrealeditor"].GpuMemory, "video memory");
            t.Check(Math.Abs(ResourceNames.TotalCpu(prev, cur, 4) - 25) < 0.01, "total from idle time");
            t.Equal(0.0, ResourceNames.TotalCpu(null, cur, 4), "no total without a previous read");
            var first = ResourceNames.Group(null, cur, 4, null, null, null, null);
            t.Check(first.All(a => a.Cpu == 0), "the first read has no shares");

            // Network: bytes between the reads, new processes from their start, unknown stays unknown.
            prev.Procs[0].NetIn = 1000000; prev.Procs[0].NetOut = 0;
            cur.Procs[0].NetIn = 26000000; cur.Procs[0].NetOut = 2500000;      // 25 MB in 2 s = 100 Mbps; 10 Mbps up
            cur.Procs[2].NetIn = 250000; cur.Procs[2].NetOut = 0;              // started since the last read: 1 Mbps
            cur.Procs[3].NetIn = 9000000; cur.Procs[3].NetOut = 9000000;       // could not be read before: not known yet
            var netApps = ResourceNames.Group(prev, cur, 4, null, null, null, null).ToDictionary(a => a.Key);
            t.Check(Math.Abs(netApps["vortex"].NetDown - 101) < 0.001 && Math.Abs(netApps["vortex"].NetUp - 10) < 0.001, "network use of an app's processes added up (" + netApps["vortex"].NetDown + ")");
            t.Check(double.IsNaN(netApps["teams"].Net) && double.IsNaN(netApps["unrealeditor"].Net), "network use that is not known is not shown as 0");
            t.Equal(0.0, NetCounters.Mbps(500, 100, 1), "a count that went back is 0");

            // A reused pid (different start time) is not compared with the old process.
            var reused = new ProcSnapshot { Time = now, Clock = 12 * f, Procs = { P(100, 1, "Vortex.exe", 50000000, 1, 5000) } };
            t.Equal(0.0, ResourceNames.Group(prev, reused, 4, null, null, null, null).Single().Cpu, "a reused pid starts from nothing");
        }

        static ResourceRecord Rec(DateTime time, double cpu, double w1, double w2, params AppRecord[] apps)
        {
            var r = new ResourceRecord { Time = time, Cpu = cpu, MemUsedMb = 60000, MemTotalMb = 128000 };
            r.Gpus.Add(new GpuRecord { Name = "NVIDIA GeForce RTX 5090", Watts = w1, MaxWatts = w1 + 10, Util = 50 });
            r.Gpus.Add(new GpuRecord { Name = "NVIDIA GeForce RTX 3070", Watts = w2, MaxWatts = w2 + 5, Util = 90 });
            r.Apps.AddRange(apps);
            return r;
        }

        static AppRecord App(string key, string name, double cpu, double gpu = 0, string card = "", long mem = 1000) { return new AppRecord { Key = key, Name = name, Cpu = cpu, Gpu = gpu, Card = card, MemMb = mem, Procs = 1 }; }

        static void Records(T t)
        {
            var time = new DateTime(2026, 12, 7, 15, 2, 5, 250, DateTimeKind.Local);
            var r = Rec(time, 43.2, 396.4, 210, App("unrealeditor", "Unreal | Editor", 9.5, 97, "RTX 3070", 14000), App("vortex", "Sample Browser", 30));
            r.Gpus.Add(new GpuRecord { Name = "AMD Radeon(TM) Graphics", Util = 3 });
            string line = r.Format();
            t.Check(line.StartsWith("r1\t") && !line.Contains("\n"), "one tab-separated line");
            var back = ResourceRecord.Parse(line);
            t.Check(back != null, "parsed back");
            t.Equal(time, back.Time, "time to the millisecond");
            t.Equal(43.2, back.Cpu, "processor");
            t.Equal(3, back.Gpus.Count, "cards");
            t.Equal(396.4, back.Gpus[0].Watts, "watts");
            t.Check(double.IsNaN(back.Gpus[2].Watts) && back.Gpus[2].Util == 3, "no watts stays unknown");
            t.Equal("Unreal / Editor", back.Apps[0].Name, "separators in names are replaced");
            t.Equal("RTX 3070", back.Apps[0].Card, "card");
            t.Equal(14000L, back.Apps[0].MemMb, "memory");
            t.Equal(406.4 + 215, back.PeakWatts, "peak watts added up");
            t.Check(ResourceRecord.Parse("garbage") == null && ResourceRecord.Parse("r1\t12") == null && ResourceRecord.Parse("r2\t1\t2\t3\t4\t") == null, "other lines refused");
            t.Check(ResourceRecord.Parse("r1\t" + new DateTimeOffset(time).ToUnixTimeMilliseconds() + "\t5\t1\t2\t") != null, "a moment with no cards and no apps");

            // Network: optional fields, so older recordings read back and older versions skip them.
            t.Check(!back.HasNet && back.Apps[0].Net == 0, "a recording without network numbers");
            r.NetDown = 412.3; r.NetUp = 8.1; r.Apps[1].NetDown = 400.25; r.Apps[1].NetUp = 0.5;
            var net = ResourceRecord.Parse(r.Format());
            t.Check(net.NetDown == 412.3 && net.NetUp == 8.1 && net.Apps.Count == 2, "adapter totals read back, and are not taken for an app");
            t.Check(net.Apps[1].NetDown == 400.25 && net.Apps[1].NetUp == 0.5 && net.Apps[0].Net == 0, "an app's network use read back");
            t.Check(ResourceTimeline.AppLine(net.Apps[1]).Contains("network 400 Mbps down, 0.5 Mbps up"), "network use in words");
            t.Check(ResourceTimeline.Describe(net)[1].Contains("network 412 Mbps down"), "the total in words");
            t.Check(ResourceTimeline.Combine(new[] { net, back })["vortex"].PeakNet == 400.75, "highest network use over a stretch");

            r.Apps[0].VramMb = 5437115; r.Apps[1].VramMb = 28000;
            var odd = ResourceRecord.Parse(r.Format());
            t.Check(odd.Apps[0].VramMb == 0 && odd.Apps[1].VramMb == 28000, "impossible video memory in an old recording is left out");

            // What is kept of a reading.
            var s = new ResourceSample { Time = time, HasCpu = true, Cpu = 50, MemUsedMb = 1, MemTotalMb = 2 };
            for (int i = 0; i < 30; i++) s.Apps.Add(new AppUse { Key = "app" + i, Name = "App " + i, Cpu = i * 0.1, Memory = (30 - i) * (1L << 20) });
            s.Apps.Add(new AppUse { Key = "gpuapp", Name = "GPU app", Gpu = 90, GpuCard = "RTX 5090", GpuMemory = 20L << 30 });
            s.Apps.Add(new AppUse { Key = "netapp", Name = "Net app", NetDown = 90, NetUp = 2 });
            var kept = ResourceRecord.FromSample(s);
            var keys = kept.Apps.Select(a => a.Key).ToList();
            t.Check(keys.Contains("app29") && keys.Contains("app22"), "busiest by processor kept");
            t.Check(!keys.Contains("app21") || keys.Count(k => k.StartsWith("app")) <= 16, "not everything");
            t.Check(keys.Contains("app0") && keys.Contains("app7"), "largest by memory kept");
            t.Check(keys.Contains("gpuapp") && kept.Apps.First(a => a.Key == "gpuapp").VramMb == 20480, "busiest by graphics kept, with video memory");
            t.Check(keys.Contains("netapp") && kept.Apps.First(a => a.Key == "netapp").NetDown == 90 && !kept.HasNet, "busiest by network kept");
            t.Check(keys.Count <= 24 && keys.Count == keys.Distinct().Count(), "each app once");
        }

        static void Files(T t)
        {
            string folder = ResourceLog.Folder;
            t.Check(folder.IndexOf("TweakBench-tests", StringComparison.OrdinalIgnoreCase) >= 0 || Environment.GetEnvironmentVariable("TWEAKBENCH_DATA") != null, "tests write to a temporary folder");
            if (Environment.GetEnvironmentVariable("TWEAKBENCH_DATA") == null) return;
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
            DateTime now = DateTime.Now;
            DateTime today = now.Date.AddHours(Math.Min(now.Hour, 1)), yesterday = now.Date.AddDays(-1).AddHours(12), old = now.Date.AddDays(-5).AddHours(12);
            ResourceLog.Append(Rec(old, 10, 1, 1));
            ResourceLog.Append(Rec(yesterday, 20, 1, 1));
            ResourceLog.Append(Rec(yesterday.AddSeconds(5), 21, 1, 1));
            ResourceLog.Append(Rec(today, 30, 1, 1));
            t.Equal(4, ResourceLog.Read(now.AddDays(-10), now.AddMinutes(1)).Count, "every record read back");
            File.AppendAllText(ResourceLog.DayFile(yesterday.Date), "r1\t12");   // a half-written last line
            ResourceLog.Tidy(now, 3);
            t.Check(!File.Exists(ResourceLog.DayFile(old.Date)) && !File.Exists(ResourceLog.DayFile(old.Date) + ".gz"), "days past the limit deleted");
            t.Check(File.Exists(ResourceLog.DayFile(yesterday.Date) + ".gz") && !File.Exists(ResourceLog.DayFile(yesterday.Date)), "a finished day is compressed");
            t.Check(File.Exists(ResourceLog.DayFile(today.Date)), "today stays plain");
            var all = ResourceLog.Read(now.AddDays(-10), now.AddMinutes(1));
            t.Equal(3, all.Count, "compressed days read back");
            t.Check(all[0].Cpu == 20 && all[2].Cpu == 30, "oldest first");

            // More lines for a day that was already compressed (written after sleeping over midnight) are merged, not lost.
            ResourceLog.Append(Rec(yesterday.AddMinutes(1), 22, 1, 1));
            ResourceLog.Tidy(now, 3);
            t.Equal(3, ResourceLog.Read(yesterday.Date, yesterday.Date.AddDays(1).AddSeconds(-1)).Count, "merged into the compressed day");
            t.Check(ResourceLog.Days().Count == 2 && ResourceLog.Size() > 0, "days and size");

            // The size cap deletes the oldest days, never today.
            ResourceLog.Tidy(now, 30, 1);
            t.Check(!File.Exists(ResourceLog.DayFile(yesterday.Date) + ".gz") && File.Exists(ResourceLog.DayFile(today.Date)), "size cap: oldest first, today kept");
            t.Check(Directory.GetFiles(folder, "*.tmp").Length == 0, "no temporary files left");
            Directory.Delete(folder, true);
            t.Equal(0, ResourceLog.Read(now.AddDays(-1), now).Count, "no folder: nothing, no error");
        }

        static void Timeline(T t)
        {
            DateTime from = new DateTime(2026, 12, 7, 14, 50, 0);
            var recs = new List<ResourceRecord>();
            for (int i = 0; i < 120; i++)    // 10 minutes, every 5 seconds
            {
                DateTime time = from.AddSeconds(5 * i);
                if (i >= 48 && i < 60) continue;   // a minute not recorded
                bool game = i >= 70 && i < 90;
                var apps = new List<AppRecord> { App("vortex", "Sample Browser", 20, 0, "", 60000), App("claude", "Claude", 2) };
                if (game) apps.Add(App("unrealeditor", "Unreal Editor", 9, 97, "RTX 3070", 14000));
                recs.Add(Rec(time, game ? 40 : 25, 40, game ? 210 : 15, apps.ToArray()));
            }
            DateTime to = from.AddMinutes(10);
            var b = ResourceTimeline.Buckets(recs, from, to, 10);
            t.Equal(10, b.Count, "ten bars");
            t.Equal(12, b[0].Count, "a minute of readings in a bar");
            t.Check(!b[4].HasData && b[3].HasData, "the unrecorded minute is empty");
            t.Equal(20.0, b[0].Apps["vortex"].Cpu, "app average");
            t.Equal(9.0, b[6].Apps["unrealeditor"].Cpu, "a whole bar of the game");
            t.Equal(4.5, b[7].Apps["unrealeditor"].Cpu, "an app absent from part of a bar averages with zeros");
            t.Equal(215.0, b[6].PeakWatts["NVIDIA GeForce RTX 3070"], "highest second per card");
            t.Equal(210.0, b[6].Watts["NVIDIA GeForce RTX 3070"], "average per card");
            t.Equal(112.5, b[7].Watts["NVIDIA GeForce RTX 3070"], "average over a mixed bar");
            t.Check(b[7].Peak != null && b[7].Peak.PeakWatts > 250, "the peak moment of a bar is the game");
            t.Equal(2, ResourceTimeline.Cards(recs).Count, "cards in order");

            var top = ResourceTimeline.TopApps(recs, 2);
            t.Check(top.Count == 2 && top[0] == "vortex" && top.Contains("unrealeditor"), "palette: the apps that mattered most (" + string.Join(",", top) + ")");

            var peaks = ResourceTimeline.Peaks(recs, 3, TimeSpan.FromMinutes(2));
            var power = peaks.Where(p => p.Kind == "power").ToList();
            t.Check(power.Count >= 1 && power[0].Record.Time >= from.AddSeconds(350) && power[0].Record.Time < from.AddSeconds(450), "the highest power is the game run");
            t.Check(power.Zip(power.Skip(1), (x, y) => Math.Abs((x.Record.Time - y.Record.Time).TotalSeconds)).All(s => s >= 120), "peaks of a kind are apart");
            t.Check(power[0].Title.Contains("RTX 3070") && power[0].Title.Contains(" W"), "peak title names the cards");
            t.Check(peaks.Any(p => p.Kind == "cpu") && peaks.Any(p => p.Kind == "memory"), "processor and memory peaks");
            t.Check(ResourceTimeline.Peaks(recs.Select(r => { var c = Rec(r.Time, 5, double.NaN, double.NaN); c.Gpus.ForEach(g => g.MaxWatts = double.NaN); return c; }).ToList()).All(p => p.Kind != "power" && p.Kind != "cpu"), "no power peaks without watts, no processor peaks when idle");

            var gaps = ResourceTimeline.Gaps(recs, from, to);
            t.Check(gaps.Count == 1 && gaps[0].Item1 == from.AddSeconds(235) && gaps[0].Item2 == from.AddSeconds(300), "the unrecorded minute is a gap");
            string report = ResourceTimeline.Report(recs, from, to, "test");
            t.Check(report.Contains("Unreal Editor") && report.Contains("graphics 97% on RTX 3070") && report.Contains("not recorded"), "report names the app, its card and the gap");
            t.Check(ResourceTimeline.Report(new List<ResourceRecord>(), from, to, "x").Contains("Nothing was recorded"), "empty report");
            var lines = ResourceTimeline.Describe(recs[75]);
            t.Check(lines.Any(l => l.StartsWith("RTX 3070: 210 W")) && lines.Any(l => l.Contains("Unreal Editor: processor 9.0%, graphics 97% on RTX 3070")), "a moment in words: " + string.Join(" / ", lines));
            t.Equal("68 GB", ResourceTimeline.Gb(69632), "GB");
            t.Equal("1.5 GB", ResourceTimeline.Gb(1536), "GB with a decimal");
            t.Equal("512 MB", ResourceTimeline.Gb(512), "MB");

            var demo = ResourceTimeline.Demo(new DateTime(2026, 12, 7, 18, 0, 0), TimeSpan.FromHours(1));
            t.Check(demo.Count == 721 && demo.All(r => ResourceRecord.Parse(r.Format()) != null), "demo records are valid");
        }

        static void Advice(T t)
        {
            var s = new ResourceSample { HasCpu = true, Cpu = 92, MemUsedMb = 120000, MemTotalMb = 128000 };
            s.Apps.Add(new AppUse { Key = "vortex", Name = "Sample Browser", Cpu = 48, Memory = 68L << 30, Processes = 221 });
            s.Apps.Add(new AppUse { Key = "unrealeditor", Name = "Unreal Editor", Cpu = 9, Gpu = 97, GpuCard = "RTX 3070", Processes = 1 });
            s.Gpus.Add(new GpuReading { Name = "NVIDIA GeForce RTX 3070", Watts = 148, LimitW = 150, Util = 98 });
            s.Gpus.Add(new GpuReading { Name = "NVIDIA GeForce RTX 5090", Watts = 40, LimitW = 400, Util = 5 });
            var f = ResourceAdvice.Now(s);
            t.Check(f.Any(x => x.Kind == "bad" && x.Text.Contains("nearly fully busy") && x.Text.Contains("Sample Browser uses 48%")), "busy processor names the app");
            t.Check(f.Any(x => x.Kind == "bad" && x.Text.StartsWith("Memory is nearly full") && x.Text.Contains("Sample Browser holds 68 GB")), "full memory names the app");
            t.Check(f.Any(x => x.Text.Contains("RTX 3070 is fully busy") && x.Text.Contains("at its power limit") && x.Text.Contains("Unreal Editor is using it")), "busy card at its limit names the app");
            t.Check(!f.Any(x => x.Text.Contains("RTX 5090")), "an idle card is not mentioned");
            t.Check(f.Any(x => x.Text.Contains("221 processes")), "many processes explained");
            var quiet = ResourceAdvice.Now(new ResourceSample { HasCpu = true, Cpu = 8, MemUsedMb = 30000, MemTotalMb = 128000 });
            t.Check(quiet.Count == 1 && quiet[0].Kind == "good", "nothing straining");
            t.Equal(0, ResourceAdvice.Now(new ResourceSample()).Count, "nothing to say before the first full read");
        }

        static void Power(T t)
        {
            var avg = new ResourceRecorder.PowerAverager();
            avg.Add(new[] { new GpuReading { Name = "A", Watts = 100, Util = 50, LimitW = 400 }, new GpuReading { Name = "B", Watts = 10 } });
            avg.Add(new[] { new GpuReading { Name = "A", Watts = 300, Util = 70 }, new GpuReading { Name = "B", Watts = double.NaN } });
            var r = avg.Take();
            t.Check(r.Count == 2 && r[0].Watts == 200 && r[0].MaxWatts == 300 && r[0].Util == 60 && r[0].LimitW == 400, "average, highest second, load and limit");
            t.Check(r[1].Watts == 10 && r[1].MaxWatts == 10, "missing seconds left out");
            t.Equal(0, avg.Take().Count, "starts again after Take");
        }

        /// <summary>Read-only reads of this PC: the process list, the sampler, the cards. Nothing is changed.</summary>
        static void LivePc(T t)
        {
            var snap = ProcReader.Read();
            int self = Process.GetCurrentProcess().Id;
            t.Check(snap.Procs.Count > 10 && snap.Procs.Any(p => p.Pid == self && p.Image.StartsWith("TweakBench.Tests", StringComparison.OrdinalIgnoreCase)), "this test is in the process list");
            t.Check(snap.Procs.Any(p => p.Pid == 4) && snap.IdleTime > 0, "System and idle time");
            t.Check(snap.Procs.First(p => p.Pid == self).Memory > 1 << 20, "private memory read");
            long used, total;
            ProcReader.Memory(out used, out total);
            t.Check(total > 1024 && used > 0 && used <= total, "memory totals");
            using (var sampler = new ResourceSampler())
            {
                var first = sampler.Sample();
                t.Check(!first.HasCpu && first.Apps.Count > 5, "first read: apps, no shares");
                var spin = Stopwatch.StartNew();
                while (spin.ElapsedMilliseconds < 400) { }   // use some processor so this test shows up
                var second = sampler.Sample();
                t.Check(second.HasCpu && second.Cpu > 0 && second.Cpu <= 100, "second read has a total");
                var me = second.Apps.FirstOrDefault(a => a.Procs.Any(p => p.Pid == self));
                t.Check(me != null && me.Cpu > 0, "this test used some processor");
                t.Check(ResourceRecord.Parse(ResourceRecord.FromSample(second).Format()) != null, "a live reading makes a valid record");
            }
            // Network counters, where Windows has them: 4 MB sent to ourselves over loopback shows up in both directions.
            if (NetCounters.Supported)
            {
                Func<ProcInfo> read = () => { var sn = ProcReader.Read(); NetCounters.Fill(sn); return sn.Procs.First(p => p.Pid == self); };
                var before = read();
                Loopback(4 << 20);
                var after = read();
                t.Check(after.NetIn - before.NetIn >= 4 << 20 && after.NetOut - before.NetOut >= 4 << 20, "this test's own traffic is counted");
            }
            double down, up;
            var totals = new AdapterTotals();
            totals.Read(out down, out up);
            t.Check(double.IsNaN(down) && double.IsNaN(up), "no adapter totals on the first read");
            System.Threading.Thread.Sleep(50);
            totals.Read(out down, out up);
            t.Check(double.IsNaN(down) || down >= 0, "adapter totals on the second");
            GpuAdapters.Read();   // must not throw on any PC
            Nvml.Read();
        }

        static void Loopback(int bytes)
        {
            var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
            listener.Start();
            try
            {
                using (var client = new System.Net.Sockets.TcpClient())
                {
                    client.Connect((System.Net.IPEndPoint)listener.LocalEndpoint);
                    using (var server = listener.AcceptTcpClient())
                    {
                        var buffer = new byte[65536];
                        for (int sent = 0; sent < bytes; sent += buffer.Length)
                        {
                            client.GetStream().Write(buffer, 0, buffer.Length);
                            for (int got = 0; got < buffer.Length;) got += server.GetStream().Read(buffer, got, buffer.Length - got);
                        }
                    }
                }
            }
            finally { listener.Stop(); }
        }

        /// <summary>End: only the listed process, and not a pid that now belongs to another one. Uses a process this test starts.</summary>
        static void Ending(T t)
        {
            var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "ping.exe"), "-n 30 127.0.0.1") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
            using (var child = Process.Start(psi))
            {
                try
                {
                    var info = ProcReader.Read().Procs.First(p => p.Pid == child.Id);
                    string problem;
                    int n = ProcessEnder.End(new[] { new ProcUse { Pid = child.Id, CreateTime = info.CreateTime + 50000000 } }, out problem);
                    t.Check(n == 0 && !child.HasExited, "a different start time (a reused pid) is left alone");
                    n = ProcessEnder.End(new[] { new ProcUse { Pid = child.Id, CreateTime = info.CreateTime } }, out problem);
                    t.Check(n == 1 && problem == null && child.WaitForExit(5000), "the listed process is ended");
                    n = ProcessEnder.End(new[] { new ProcUse { Pid = Process.GetCurrentProcess().Id } }, out problem);
                    t.Check(n == 0, "never itself");
                }
                finally { try { if (!child.HasExited) child.Kill(); } catch (Exception) { } }
            }
        }
    }
}
