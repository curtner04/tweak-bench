using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Management;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace TweakBench.Tools
{
    public enum CheckStatus { Problem = 0, Warning = 1, Good = 2, Info = 3, Skipped = 4 }

    /// <summary>One result of the diagnostic: an area (Graphics, Memory...), what was checked, and what it means.</summary>
    public sealed class DiagCheck
    {
        public string Area = "";
        public string Name = "";
        public CheckStatus Status = CheckStatus.Info;
        public string Summary = "";
        public List<string> Details = new List<string>();
        public List<string> Advice = new List<string>();

        /// <summary>Stable name of the check ("cpu.load"), used to compare runs and remember answers. "" for the network checks.</summary>
        public string Id = "";
        /// <summary>What kind of trouble it found, when a check can find several ("slow", "hot"...).</summary>
        public string Kind = "";
        public DiagPart Part = DiagPart.None;
        /// <summary>It comes from Windows' records of the last weeks, not from something measured in this run.</summary>
        public bool FromLogs;
        /// <summary>The newest event behind it, for findings from the logs.</summary>
        public DateTime? LastSeen;
        /// <summary>The person said what this was, and it has not happened since.</summary>
        public bool Explained;
        /// <summary>The measured number in words ("62% of base speed"), to compare with the run before.</summary>
        public string Metric = "";
        /// <summary>After testing again: when, and what it said before.</summary>
        public DateTime? Retested;
        public string Before = "";
        /// <summary>The processor test only: the power state during the test, and whether it was slow from the first seconds.</summary>
        public PowerState Power;
        public bool SlowFromStart;
        /// <summary>Hardware ids of devices without a working driver, to look one up.</summary>
        public List<string> HardwareIds = new List<string>();
        public List<DiagCause> Causes = new List<DiagCause>();
        public List<DiagAction> Actions = new List<DiagAction>();

        /// <summary>Still needs attention: a problem or warning the person has not explained.</summary>
        public bool Matters { get { return (Status == CheckStatus.Problem || Status == CheckStatus.Warning) && !Explained; } }

        public DiagCheck(string area, string name) { Area = area; Name = name; }
        public DiagCheck Set(CheckStatus s, string summary) { Status = s; Summary = summary; return this; }

        /// <summary>Where the finding comes from: tested in this run, or an older record and its date. "" when that adds nothing.</summary>
        public string When(DateTime started)
        {
            if (Retested.HasValue && !FromLogs) return "Tested again at " + Retested.Value.ToString("t", CultureInfo.CurrentCulture) + (Before.Length == 0 ? "." : ". Before: " + Before + "." + (Metric.Length > 0 ? " Now: " + Metric + "." : ""));
            if (FromLogs && LastSeen.HasValue)
                return LastSeen.Value >= started ? "From Windows' records. It happened during this run." : "From Windows' records, not this run's tests. Last at " + EventAnalyzer.When(LastSeen.Value, null, started) + ".";
            return "";
        }
    }

    /// <summary>A step-by-step fix for something a check found: why, the steps (for the make recognised, if any), shortcuts and how to confirm it worked.</summary>
    public sealed class DiagGuide
    {
        public string Id = "", Title = "", Why = "", Variant = "", After = "";
        /// <summary>How much it matters: Problem (do this first), Warning (worth doing) or Info (a nice improvement).</summary>
        public CheckStatus Impact = CheckStatus.Info;
        public List<string> Steps = new List<string>();
        /// <summary>Shortcuts as (label, target): an http(s) URL, "page:&lt;id&gt;" for a Tweak Bench page, "devmgmt" for Device Manager, or "copy" for copying the report.</summary>
        public List<KeyValuePair<string, string>> Links = new List<KeyValuePair<string, string>>();

        public DiagGuide(string id, string title, CheckStatus impact) { Id = id; Title = title; Impact = impact; }
    }

    public sealed class DiagOptions
    {
        /// <summary>Seconds of full load on every processor core (0 = skip).</summary>
        public int CpuSeconds = 30;
        /// <summary>Seconds for testing each core alone afterwards, shared between them (0 = skip).</summary>
        public int CoreSeconds;
        /// <summary>Megabytes of memory to write and read back (0 = skip). Capped at a quarter of the free memory.</summary>
        public int MemoryMb = 2048;
        /// <summary>Test most of the free memory instead, for at least this long (0 = the quick test above, 1 = one full round).</summary>
        public int MemorySeconds;
        /// <summary>Seconds of stress test on each graphics card (0 = skip), and the program that runs it.</summary>
        public int GpuSeconds;
        public string Exe;
        /// <summary>For the check of Windows' own files (null = skip).</summary>
        public TweakBench.Core.ISystem System;
        /// <summary>Each card's last benchmark, by name.</summary>
        public Func<string, GpuScore> LastScore = name => null;
        /// <summary>How far back the logs are read for driver errors and crashes.</summary>
        public int LogDays = 30;
        /// <summary>Which parts to run (testing one finding again runs only its part).</summary>
        public DiagPart Parts = DiagPart.All;
    }

    public sealed class DiagReport
    {
        public DateTime Started;
        public TimeSpan Took;
        public bool Cancelled;
        public List<DiagCheck> Checks = new List<DiagCheck>();
        /// <summary>Guided fixes for what was found (network check and bufferbloat test), most useful first.</summary>
        public List<DiagGuide> Guides = new List<DiagGuide>();
        public NetworkSummary Network;

        /// <summary>True for "Run diagnostic" on this PC, whose headline names each finding and tells this run and older records apart.</summary>
        public bool IsPc;
        /// <summary>The state causes are judged with; kept so testing one part again can judge the whole report.</summary>
        public DiagContext Context;
        /// <summary>This run's graphics benchmarks, to compare the next run with.</summary>
        public List<GpuScore> Scores = new List<GpuScore>();

        public int Count(CheckStatus s) { return Checks.Count(c => c.Status == s && !c.Explained); }

        /// <summary>What needs attention, worst first; what this run measured comes before older records.</summary>
        public List<DiagCheck> Findings { get { return Checks.Where(c => c.Matters).OrderBy(c => c.FromLogs).ThenBy(c => c.Status).ToList(); } }

        string PcHeadline()
        {
            var now = Findings.Where(c => !c.FromLogs).ToList();
            var logs = Findings.Where(c => c.FromLogs).ToList();
            if (now.Count + logs.Count == 0) return "Everything checked looks healthy.";
            string first = now.Count == 0 ? "This run's tests found nothing wrong."
                : string.Join(" ", new[] { Part("This run found a problem: ", now, CheckStatus.Problem), Part(now.Any(c => c.Status == CheckStatus.Problem) ? "Worth a look: " : "This run found something worth a look: ", now, CheckStatus.Warning) }.Where(s => s.Length > 0));
            return first + (logs.Count == 0 ? "" : " Windows' records from the last weeks also show: " + Names(logs) + ".");
        }

        static string Part(string intro, List<DiagCheck> list, CheckStatus s)
        {
            var some = list.Where(c => c.Status == s).ToList();
            return some.Count == 0 ? "" : intro + Names(some) + ".";
        }

        static string Names(List<DiagCheck> list) { return string.Join("; ", list.Select(c => (c.Area.StartsWith("Windows") ? c.Area : c.Area.ToLowerInvariant()) + " (" + char.ToLowerInvariant(c.Name[0]) + c.Name.Substring(1) + ")")); }

        /// <summary>Puts freshly tested parts into this report, noting what each check said before.</summary>
        public void Merge(DiagReport again, DiagPart parts)
        {
            var old = Checks.Where(c => (c.Part & parts) != 0).ToList();
            foreach (var c in again.Checks)
            {
                c.Retested = again.Started;
                var was = old.FirstOrDefault(o => o.Id.Length > 0 && o.Id == c.Id && o.Name == c.Name);
                if (was != null && was.Status != CheckStatus.Skipped) c.Before = was.Metric.Length > 0 ? was.Metric : Diagnostics.PillWord(was.Status);
            }
            var areas = Checks.Select(c => c.Area).Concat(again.Checks.Select(c => c.Area)).Distinct().ToList();
            Checks = Checks.Except(old).Concat(again.Checks).OrderBy(c => areas.IndexOf(c.Area)).ThenBy(c => c.Status).ToList();
            Context = again.Context ?? Context;
        }

        /// <summary>One sentence: the overall result, naming the areas with problems.</summary>
        public string Headline
        {
            get
            {
                if (IsPc && Checks.Any(c => c.Status != CheckStatus.Skipped)) return PcHeadline();
                var bad = Checks.Where(c => c.Status == CheckStatus.Problem).Select(c => c.Area).Distinct().ToList();
                var warn = Checks.Where(c => c.Status == CheckStatus.Warning).Select(c => c.Area).Distinct().Where(a => !bad.Contains(a)).ToList();
                if (bad.Count > 0) return "Problems found: " + Diagnostics.Join(bad) + (warn.Count > 0 ? ". Worth a look: " + Diagnostics.Join(warn) : "") + ".";
                if (warn.Count > 0) return "No clear failures. Worth a look: " + Diagnostics.Join(warn) + ".";
                if (Checks.Count > 0 && Checks.All(c => c.Status == CheckStatus.Skipped)) return "Nothing could be tested: " + Checks[0].Summary;
                return "Everything checked looks healthy.";
            }
        }

        public string Text(string header)
        {
            var sb = new StringBuilder();
            sb.AppendLine(header);
            sb.AppendLine("Run " + Started.ToString("f", CultureInfo.CurrentCulture) + ", took " + EventAnalyzer.Duration(Took) + (Cancelled ? " (stopped early)" : "") + ".");
            sb.AppendLine();
            sb.AppendLine(Headline);
            foreach (var area in Checks.GroupBy(c => c.Area))
            {
                sb.AppendLine();
                sb.AppendLine("== " + area.Key + " ==");
                foreach (var c in area)
                {
                    sb.AppendLine("[" + (c.Explained ? "EXPLAINED" : Diagnostics.StatusWord(c.Status)) + "] " + c.Name + ": " + c.Summary);
                    if (c.When(Started).Length > 0) sb.AppendLine("    " + c.When(Started));
                    foreach (string d in c.Details) sb.AppendLine("    " + d);
                    foreach (string a in c.Advice) sb.AppendLine("    -> " + a);
                    if (c.Causes.Count > 0) sb.AppendLine("    It could be:");
                    foreach (var k in c.Causes)
                    {
                        string mark = k.Measured ? "ruled out by the test" : k.RuledOutAt.HasValue ? "checked by the user" : k.Likely ? "likely" : "open";
                        sb.AppendLine("      (" + mark + ") " + k.Text + "." + (k.Evidence.Length > 0 ? " " + k.Evidence : ""));
                    }
                    string left = DiagCauses.Left(c);
                    if (left.Length > 0) sb.AppendLine("    " + left);
                }
            }
            if (Guides.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine("== Suggested fixes ==");
                foreach (var g in Guides)
                {
                    sb.AppendLine("* " + g.Title + (g.Variant.Length > 0 ? " (" + g.Variant + ")" : ""));
                    if (g.Why.Length > 0) sb.AppendLine("    " + g.Why);
                    for (int i = 0; i < g.Steps.Count; i++) sb.AppendLine("    " + (i + 1) + ". " + g.Steps[i]);
                    foreach (var l in g.Links) if (l.Value.StartsWith("http", StringComparison.OrdinalIgnoreCase)) sb.AppendLine("    " + l.Key + ": " + l.Value);
                    if (g.After.Length > 0) sb.AppendLine("    Afterwards: " + g.After);
                }
            }
            return sb.ToString();
        }
    }

    /// <summary>One sample of an NVIDIA card from nvidia-smi.</summary>
    public sealed class GpuSample
    {
        public int Index;
        public string Name = "";
        public double TempC = double.NaN, PowerW = double.NaN, Util = double.NaN, ClockMhz = double.NaN, MemUsedMb = double.NaN;
        public int PcieGen, PcieGenMax, PcieWidth, PcieWidthMax;
        public bool HwSlowdown, HwThermal, HwPowerBrake, SwThermal, SwPower;
        public string Driver = "";
    }

    /// <summary>
    /// "Run diagnostic": checks the graphics card, memory, processor, drives, battery, devices and stability. Everything is read-only except
    /// the short load tests (processor and memory), which only use this program's own memory. Nothing is changed on the PC.
    /// </summary>
    public static class Diagnostics
    {
        public const string Graphics = "Graphics card", Memory = "Memory", Processor = "Processor", Storage = "Drives", Battery = "Battery",
            Devices = "Devices", Stability = "Stability", Overview = "This PC", Software = "Windows and programs", Sound = "Sound";

        public static string StatusWord(CheckStatus s)
        {
            switch (s)
            {
                case CheckStatus.Problem: return "PROBLEM";
                case CheckStatus.Warning: return "WORTH A LOOK";
                case CheckStatus.Good: return "OK";
                case CheckStatus.Skipped: return "SKIPPED";
                default: return "INFO";
            }
        }

        public static string PillWord(CheckStatus s)
        {
            switch (s)
            {
                case CheckStatus.Problem: return "Problem";
                case CheckStatus.Warning: return "Worth a look";
                case CheckStatus.Good: return "OK";
                case CheckStatus.Info: return "Info";
                default: return "Skipped";
            }
        }

        public static string Join(List<string> items)
        {
            string s = string.Join(", ", items).ToLowerInvariant();
            int i = s.LastIndexOf(", ", StringComparison.Ordinal);
            return i < 0 ? s : s.Substring(0, i) + " and " + s.Substring(i + 2);
        }

        static string N(double v, string f = "0") { return v.ToString(f, CultureInfo.CurrentCulture); }

        /// <summary>Runs every check. <paramref name="progress"/> gets a step description and a percentage (any thread).</summary>
        public static DiagReport Run(DiagOptions o, Action<string, int> progress, CancellationToken ct)
        {
            var r = new DiagReport { Started = DateTime.Now, IsPc = true };
            var watch = Stopwatch.StartNew();
            progress = progress ?? ((s, p) => { });
            r.Context = ReadContext();
            StayAwake(true);
            var steps = new List<Tuple<DiagPart, string, Action>>
            {
                Step(DiagPart.Overview, "Looking at this PC", () => r.Checks.Add(OverviewCheck(r.Context))),
                Step(DiagPart.Graphics, "Checking the graphics card", () => r.Checks.AddRange(GpuChecks())),
                Step(DiagPart.Logs, "Reading the event logs (" + o.LogDays + " days)", () => r.Checks.AddRange(LogChecks(o.LogDays, ct))),
                Step(DiagPart.Devices, "Checking devices and drivers", () => r.Checks.Add(DeviceCheck())),
                Step(DiagPart.Storage, "Checking drives", () => r.Checks.AddRange(StorageChecks())),
                Step(DiagPart.Battery, "Checking the battery", () => { var b = BatteryCheck(); if (b != null) r.Checks.Add(b); }),
                Step(DiagPart.Software, "Checking Windows' own files", () => { if (o.System != null) r.Checks.Add(DeepTests.WindowsFiles(o.System)); }),
                Step(DiagPart.Memory, "Testing memory", () => r.Checks.Add(o.MemorySeconds > 0 ? DeepMemoryTest(o.MemorySeconds, ct, s => progress(s, -1)) : MemoryTest(o.MemoryMb, ct))),
                Step(DiagPart.Processor, "Putting the processor under load", () =>
                {
                    r.Checks.Add(CpuTest(o.CpuSeconds, ct, p => progress("Putting the processor under load (" + p + " of " + o.CpuSeconds + " s)", -1)));
                    if (o.CoreSeconds > 0 && !ct.IsCancellationRequested)
                    {
                        var cores = DeepTests.CoreByCore(o.CoreSeconds, ct, (i, n) => progress("Testing each core alone (thread " + (i + 1) + " of " + n + ")", -1));
                        if (!ct.IsCancellationRequested) r.Checks.Add(DeepTests.CoreVerdict(cores));
                    }
                }),
                Step(DiagPart.GraphicsLoad, "Testing the graphics card", () => { if (o.GpuSeconds > 0) GpuLoad(r, o, ct, s => progress(s, -1)); }),
                Step(DiagPart.Memory | DiagPart.Processor | DiagPart.GraphicsLoad, "Reading what Windows logged during the tests", () =>
                {
                    if (o.CpuSeconds + o.MemoryMb + o.MemorySeconds + o.GpuSeconds == 0) return;
                    var c = DeepTests.Noticed(EventLogSource.Read(r.Started, false, 2000, false, ct).Events, r.Started);
                    if (c != null) r.Checks.Add(c);
                }),
            }.Where(x => (x.Item1 & o.Parts) != 0).ToList();
            for (int i = 0; i < steps.Count; i++)
            {
                if (ct.IsCancellationRequested) { r.Cancelled = true; break; }
                progress(steps[i].Item2, i * 100 / steps.Count);
                int before = r.Checks.Count;
                try { steps[i].Item3(); }
                catch (Exception ex) { r.Checks.Add(new DiagCheck("Diagnostic", steps[i].Item2).Set(CheckStatus.Skipped, "Could not run: " + ex.Message)); }
                foreach (var c in r.Checks.Skip(before)) c.Part = steps[i].Item1;
            }
            if (ct.IsCancellationRequested) r.Cancelled = true;
            StayAwake(false);
            progress("Done", 100);
            r.Took = watch.Elapsed;
            // Problems first within each area keeps the report readable; the areas keep their order.
            var order = r.Checks.Select(c => c.Area).Distinct().ToList();
            r.Checks = r.Checks.OrderBy(c => order.IndexOf(c.Area)).ThenBy(c => c.Status).ToList();
            DiagCauses.Apply(r, r.Context, null, DateTime.Now);
            return r;
        }

        static Tuple<DiagPart, string, Action> Step(DiagPart part, string s, Action a) { return Tuple.Create(part, s, a); }

        static DiagCheck DeepMemoryTest(int seconds, CancellationToken ct, Action<string> say)
        {
            var c = new DiagCheck(Memory, "Memory test") { Id = "mem.test" };
            long free, total;
            DeepTests.Memory(out free, out total);
            var r = DeepTests.MemoryTest(Math.Max(0, free - DeepTests.ReserveMb(total)), seconds, ct, say);
            // Wrong values found before Stop are still a result.
            if (ct.IsCancellationRequested && r.Errors == 0) return c.Set(CheckStatus.Skipped, "Stopped.");
            return DeepTests.MemoryVerdict(c, r, total);
        }

        static void GpuLoad(DiagReport r, DiagOptions o, CancellationToken ct, Action<string> say)
        {
            var cards = GpuTest.Distinct(GpuTest.Adapters(), r.Context.GraphicsNames);
            if (cards.Count == 0) { r.Checks.Add(new DiagCheck(Graphics, "Stress test") { Id = "gpu.load" }.Set(CheckStatus.Skipped, "DirectX lists no graphics card.")); return; }
            string smi = NvidiaSmi();
            foreach (var card in cards)
            {
                if (ct.IsCancellationRequested) return;
                var samples = new List<GpuSample>();
                GpuTestResult result;
                using (var done = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    var watch = smi == null || card.Name.IndexOf("NVIDIA", StringComparison.OrdinalIgnoreCase) < 0 ? null : Task.Run(() =>
                    {
                        while (!done.IsCancellationRequested)
                        {
                            string error;
                            var got = ParseSmi(RunSmi(smi, out error, 10000)).Where(g => g.Name == card.Name);
                            lock (samples) samples.AddRange(got);
                            done.Token.WaitHandle.WaitOne(1000);
                        }
                    });
                    try { result = GpuTest.RunChild(o.Exe, card, o.GpuSeconds, ct, s => say(card.Name + ": " + char.ToLowerInvariant(s[0]) + s.Substring(1))); }
                    finally { done.Cancel(); if (watch != null) watch.Wait(12000); }
                }
                if (result == null) return;    // stopped
                lock (samples) r.Checks.AddRange(GpuTest.Verdict(result, samples.ToList(), o.LastScore(card.Name)));
                if (result.Fps > 0 && result.Lost.Length == 0)
                    r.Scores.Add(new GpuScore { Card = card.Name, At = DateTime.Now.ToString("o", CultureInfo.InvariantCulture), Fps = result.Fps, Math = result.MathRate, Memory = result.MemoryGbPerSecond });
            }
        }

        [System.Runtime.InteropServices.DllImport("kernel32.dll")] static extern uint SetThreadExecutionState(uint flags);

        /// <summary>Keeps the PC from going to sleep in the middle of a long test (the screen may still turn off).</summary>
        static void StayAwake(bool on) { try { SetThreadExecutionState(on ? 0x80000001 : 0x80000000); } catch (Exception) { } }

        /// <summary>What the causes are judged with, read from this PC.</summary>
        public static DiagContext ReadContext()
        {
            var x = new DiagContext { Power = PowerState.Read(), Facts = PcFacts.Read() };
            var cs = Wmi("SELECT Manufacturer, Model FROM Win32_ComputerSystem").FirstOrDefault();
            // Self-built PCs say "System manufacturer" or the like; the board then knows better.
            string pc = cs == null ? "" : Str(cs, "Manufacturer").Trim();
            x.Maker = MakerHelp.Support(pc) != null ? pc : x.Facts.Board;
            x.GraphicsNames = Wmi("SELECT Name FROM Win32_VideoController").Select(v => Str(v, "Name")).ToList();
            x.MakerApp = MakerHelp.Shortcut(MakerHelp.AppName(x.Maker));
            return x;
        }

        static IEnumerable<ManagementBaseObject> Wmi(string query, string scope = @"root\cimv2")
        {
            var list = new List<ManagementBaseObject>();
            try
            {
                using (var s = new ManagementObjectSearcher(scope, query))
                    foreach (ManagementBaseObject m in s.Get()) list.Add(m);
            }
            catch (Exception) { }
            return list;
        }

        static string Str(ManagementBaseObject m, string p) { try { return Convert.ToString(m[p], CultureInfo.InvariantCulture) ?? ""; } catch { return ""; } }
        static long Lng(ManagementBaseObject m, string p) { try { return m[p] == null ? -1 : Convert.ToInt64(m[p], CultureInfo.InvariantCulture); } catch { return -1; } }

        // ------------------------------------------------------------------ overview

        static DiagCheck OverviewCheck(DiagContext x)
        {
            var c = new DiagCheck(Overview, "Hardware").Set(CheckStatus.Info, "");
            var os = Wmi("SELECT Caption, BuildNumber, LastBootUpTime FROM Win32_OperatingSystem").FirstOrDefault();
            var cpu = Wmi("SELECT Name, NumberOfCores, NumberOfLogicalProcessors FROM Win32_Processor").FirstOrDefault();
            var cs = Wmi("SELECT Manufacturer, Model, TotalPhysicalMemory FROM Win32_ComputerSystem").FirstOrDefault();
            if (cs != null)
            {
                c.Summary = (Str(cs, "Manufacturer") + " " + Str(cs, "Model")).Trim();
                c.Details.Add("Memory: " + N(Lng(cs, "TotalPhysicalMemory") / 1073741824.0, "0.0") + " GB");
            }
            var facts = x.Facts;
            string mem = facts.MemoryLine();
            if (mem != null) c.Details.Add("Memory modules: " + mem);
            if (cpu != null) c.Details.Add("Processor: " + Str(cpu, "Name").Trim() + " (" + Str(cpu, "NumberOfCores") + " cores, " + Str(cpu, "NumberOfLogicalProcessors") + " threads)");
            foreach (var v in Wmi("SELECT Name, DriverVersion FROM Win32_VideoController")) c.Details.Add("Graphics: " + Str(v, "Name") + " (driver " + Str(v, "DriverVersion") + ")");
            string bios = facts.BiosLine(DateTime.Now);
            if (bios != null) c.Details.Add(bios);
            if (os != null)
            {
                c.Details.Add("Windows: " + Str(os, "Caption") + " build " + Str(os, "BuildNumber"));
                try
                {
                    var boot = ManagementDateTimeConverter.ToDateTime(Str(os, "LastBootUpTime"));
                    c.Details.Add("Running since " + boot.ToString("g", CultureInfo.CurrentCulture) + " (" + EventAnalyzer.Duration(DateTime.Now - boot) + ")");
                }
                catch (Exception) { }
            }
            string power = x.Power.Line();
            if (power != null) c.Details.Add("Power: " + power);
            if (c.Summary.Length == 0) c.Summary = Environment.MachineName;
            return c;
        }

        // ------------------------------------------------------------------ graphics

        public static string NvidiaSmi()
        {
            string p = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "nvidia-smi.exe");
            if (File.Exists(p)) return p;
            p = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"NVIDIA Corporation\NVSMI\nvidia-smi.exe");
            return File.Exists(p) ? p : null;
        }

        public const string SmiFields = "index,name,driver_version,temperature.gpu,power.draw,utilization.gpu,clocks.gr,memory.used,pcie.link.gen.current,pcie.link.gen.max,pcie.link.width.current,pcie.link.width.max,"
            + "clocks_throttle_reasons.hw_slowdown,clocks_throttle_reasons.hw_thermal_slowdown,clocks_throttle_reasons.hw_power_brake_slowdown,clocks_throttle_reasons.sw_thermal_slowdown,clocks_throttle_reasons.sw_power_cap";

        /// <summary>Runs nvidia-smi once (hidden). Returns its output, or null when it fails; <paramref name="error"/> gets its message.</summary>
        public static string RunSmi(string exe, out string error, int timeoutMs = 15000)
        {
            error = null;
            try
            {
                var psi = new ProcessStartInfo(exe, "--query-gpu=" + SmiFields + " --format=csv,noheader,nounits")
                { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, WindowStyle = ProcessWindowStyle.Hidden };
                using (var p = Process.Start(psi))
                {
                    var outTask = p.StandardOutput.ReadToEndAsync();
                    var errTask = p.StandardError.ReadToEndAsync();
                    if (!p.WaitForExit(timeoutMs)) { try { p.Kill(); } catch { } error = "nvidia-smi did not answer within " + timeoutMs / 1000 + " seconds."; return null; }
                    string text = outTask.Result;
                    if (p.ExitCode != 0) { error = (text + " " + errTask.Result).Trim(); return null; }
                    return text;
                }
            }
            catch (Exception ex) { error = ex.Message; return null; }
        }

        static double D(string s) { double v; return double.TryParse(s.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out v) ? v : double.NaN; }
        static int I(string s) { int v; return int.TryParse(s.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out v) ? v : 0; }
        static bool Active(string s) { s = s.Trim(); return s.Equals("Active", StringComparison.OrdinalIgnoreCase) || s == "1"; }

        /// <summary>Parses nvidia-smi CSV (noheader, nounits) for <see cref="SmiFields"/>.</summary>
        public static List<GpuSample> ParseSmi(string text)
        {
            var list = new List<GpuSample>();
            foreach (string line in (text ?? "").Split('\n'))
            {
                var f = line.Split(',');
                if (f.Length < 17) continue;
                list.Add(new GpuSample
                {
                    Index = I(f[0]), Name = f[1].Trim(), Driver = f[2].Trim(), TempC = D(f[3]), PowerW = D(f[4]), Util = D(f[5]), ClockMhz = D(f[6]), MemUsedMb = D(f[7]),
                    PcieGen = I(f[8]), PcieGenMax = I(f[9]), PcieWidth = I(f[10]), PcieWidthMax = I(f[11]),
                    HwSlowdown = Active(f[12]), HwThermal = Active(f[13]), HwPowerBrake = Active(f[14]), SwThermal = Active(f[15]), SwPower = Active(f[16]),
                });
            }
            return list;
        }

        /// <summary>Windows' device problem codes, in plain words.</summary>
        public static string DeviceCode(long code)
        {
            switch (code)
            {
                case 1: case 3: return "the driver is damaged or the PC is short of resources (code " + code + ")";
                case 10: return "the device could not start (code 10)";
                case 12: return "not enough free resources for the device (code 12)";
                case 14: case 21: return "Windows needs a restart for the device (code " + code + ")";
                case 18: return "the driver needs reinstalling (code 18)";
                case 19: return "its registry settings are damaged (code 19)";
                case 22: return "it is turned off in Device Manager (code 22)";
                case 24: return "it is missing or not working (code 24)";
                case 28: return "no driver is installed (code 28)";
                case 31: return "Windows could not load its driver (code 31)";
                case 39: return "its driver is missing or damaged (code 39)";
                case 43: return "Windows stopped it because it reported a problem (code 43)";
                case 45: return "it is not connected now (code 45)";
                case 48: return "its driver is blocked (code 48)";
                case 52: return "its driver's signature could not be checked (code 52)";
                default: return "it reports problem code " + code;
            }
        }

        static IEnumerable<DiagCheck> GpuChecks()
        {
            var checks = new List<DiagCheck>();
            var adapters = Wmi("SELECT Name, PNPDeviceID, ConfigManagerErrorCode, Status, DriverVersion, DriverDate FROM Win32_VideoController").ToList();
            foreach (var v in adapters)
            {
                string name = Str(v, "Name");
                if (name.IndexOf("Basic Display", StringComparison.OrdinalIgnoreCase) >= 0 || name.IndexOf("Remote Display", StringComparison.OrdinalIgnoreCase) >= 0 || name.IndexOf("Virtual", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                var c = new DiagCheck(Graphics, name) { Id = "gpu.adapter" };
                long code = Lng(v, "ConfigManagerErrorCode");
                if (code > 0)
                {
                    c.Set(CheckStatus.Problem, "Windows reports that " + DeviceCode(code) + ".");
                    if (code == 43)
                    {
                        c.Advice.Add("Code 43 on a graphics card is a classic sign of failing hardware, but a damaged driver can cause it too: reinstall the driver cleanly first (the NVIDIA app or the laptop maker's driver, with a clean install).");
                        c.Advice.Add("If code 43 comes back after a clean driver install and a full shutdown, the card (or on a laptop, the board it is soldered to) is the likely cause.");
                    }
                    else c.Advice.Add("Reinstall the graphics driver from the card or laptop maker, then restart.");
                }
                else c.Set(CheckStatus.Good, "Windows reports it working normally.");
                try
                {
                    string dd = Str(v, "DriverDate");
                    if (dd.Length >= 8)
                    {
                        var date = ManagementDateTimeConverter.ToDateTime(dd);
                        c.Details.Add("Driver " + Str(v, "DriverVersion") + " from " + date.ToString("d MMM yyyy", CultureInfo.CurrentCulture));
                        if ((DateTime.Now - date).TotalDays > 365 && c.Status == CheckStatus.Good) c.Advice.Add("The driver is over a year old; a newer one may fix crashes.");
                    }
                }
                catch (Exception) { }
                checks.Add(c);
            }
            bool hasNvidia = adapters.Any(a => Str(a, "Name").IndexOf("NVIDIA", StringComparison.OrdinalIgnoreCase) >= 0);
            string smi = NvidiaSmi();
            if (hasNvidia && smi == null)
                checks.Add(new DiagCheck(Graphics, "NVIDIA sensors").Set(CheckStatus.Skipped, "nvidia-smi was not found, so temperatures and clocks could not be read. It comes with the NVIDIA driver."));
            if (smi != null)
            {
                string error;
                string text = RunSmi(smi, out error);
                if (text == null)
                {
                    var c = new DiagCheck(Graphics, "NVIDIA sensors");
                    if (error != null && (error.IndexOf("lost", StringComparison.OrdinalIgnoreCase) >= 0 || error.IndexOf("Unable to determine the device handle", StringComparison.OrdinalIgnoreCase) >= 0))
                    {
                        c.Set(CheckStatus.Problem, "The NVIDIA driver cannot reach the graphics card: it has dropped off the PC's internal connection.");
                        c.Advice.Add("This often means the card is failing, overheating or not getting enough power. Shut down fully and start again; if it keeps happening, the card needs service.");
                    }
                    else c.Set(CheckStatus.Skipped, "nvidia-smi did not work" + (hasNvidia ? "" : " (no NVIDIA card found)") + ".");
                    if (error != null) c.Details.Add(error.Length > 300 ? error.Substring(0, 300) : error);
                    checks.Add(c);
                }
                else foreach (var g in ParseSmi(text)) checks.Add(SensorCheck(g, false));
            }
            if (checks.Count == 0) checks.Add(new DiagCheck(Graphics, "Graphics").Set(CheckStatus.Skipped, "No graphics card was found."));
            return checks;
        }

        /// <summary>Judges one nvidia-smi sample (or, with <paramref name="underLoad"/>, the worst of a watch).</summary>
        public static DiagCheck SensorCheck(GpuSample g, bool underLoad)
        {
            var c = new DiagCheck(Graphics, g.Name + " sensors") { Id = "gpu.sensors" }.Set(CheckStatus.Good, "");
            var parts = new List<string>();
            if (!double.IsNaN(g.TempC)) parts.Add(N(g.TempC) + " °C");
            if (!double.IsNaN(g.PowerW)) parts.Add(N(g.PowerW, "0.0") + " W");
            if (!double.IsNaN(g.ClockMhz)) parts.Add(N(g.ClockMhz) + " MHz");
            if (!double.IsNaN(g.Util)) parts.Add(N(g.Util) + "% busy");
            c.Summary = string.Join(", ", parts) + (underLoad ? " at the worst moment." : " now.");
            if (g.PcieWidth > 0) c.Details.Add("Connection: PCIe " + g.PcieGen + ".0 x" + g.PcieWidth + " (card supports up to " + g.PcieGenMax + ".0 x" + g.PcieWidthMax + ")");
            if (!string.IsNullOrEmpty(g.Driver)) c.Details.Add("NVIDIA driver " + g.Driver);
            if (!double.IsNaN(g.TempC))
            {
                if (g.TempC >= 90) { c.Kind = "hot"; c.Status = CheckStatus.Problem; c.Advice.Add("The card is running very hot. Clean the fans and vents (laptops: raise the back, use a cooling pad); old thermal paste and pads are common on cards a few years old."); }
                else if (g.TempC >= 85) { c.Kind = "hot"; c.Status = CheckStatus.Warning; c.Advice.Add("The card is running hot. Check that its fans spin and vents are clear of dust."); }
                else if (!underLoad && g.TempC >= 70 && (double.IsNaN(g.Util) || g.Util < 20)) { c.Kind = "idle-warm"; c.Status = CheckStatus.Warning; c.Advice.Add("The card is warm while nearly idle; its cooling may be clogged or a background program is using it."); }
            }
            if (g.HwSlowdown || g.HwPowerBrake)
            {
                c.Status = CheckStatus.Problem;
                c.Details.Add("The card's own hardware is slowing it down" + (g.HwPowerBrake ? " (power brake signal)" : "") + ".");
                c.Advice.Add("A hardware slowdown means the card is protecting itself from overheating or from bad power. On a laptop, try the original charger and a different power outlet; check the card's temperature.");
            }
            else if (g.HwThermal || g.SwThermal) { if (c.Status == CheckStatus.Good) c.Status = CheckStatus.Warning; c.Details.Add("It is slowing down because of heat."); }
            if (g.SwPower && underLoad) c.Details.Add("It reached its power limit (normal under heavy load).");
            if (underLoad && g.PcieWidth > 0 && g.PcieWidthMax > 0 && g.PcieWidth < g.PcieWidthMax)
            {
                if (c.Status == CheckStatus.Good) c.Status = CheckStatus.Warning;
                c.Advice.Add("Under load the card used fewer PCIe lanes (x" + g.PcieWidth + ") than it supports (x" + g.PcieWidthMax + "). On a desktop, reseat the card; on a laptop this can be by design, or a sign of a connection fault.");
            }
            if (c.Status == CheckStatus.Good) c.Advice.Clear();
            if (!underLoad) c.Details.Add("A card that is failing often looks fine when idle. Use \"Watch while you play\" to check it under load.");
            return c;
        }

        // ------------------------------------------------------------------ event logs

        static readonly Regex XidPattern = new Regex(@"Xid\s*(?:\([^)]*\))?\s*[:=]?\s*(\d{1,3})\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        /// <summary>The NVIDIA Xid error code an event's text names, or 0.</summary>
        public static int Xid(string text)
        {
            var m = XidPattern.Match(text ?? "");
            return m.Success ? int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) : 0;
        }

        public static string XidMeaning(int xid)
        {
            switch (xid)
            {
                case 13: return "a graphics engine error (often a program or an unstable overclock)";
                case 31: return "a memory page fault (usually a program or driver bug)";
                case 32: return "a corrupted command stream";
                case 43: return "a program's GPU work was stopped after an error";
                case 45: return "the driver stopped a program's GPU work";
                case 48: return "a double-bit memory error on the card (a hardware fault)";
                case 61: case 62: return "the card's internal controller stopped (often hardware or heat)";
                case 63: case 64: return "a memory page retirement problem (the card's memory is wearing)";
                case 74: return "a fault on the link between GPUs or the board";
                case 79: return "the card fell off the bus: Windows lost contact with it (hardware, heat or power)";
                case 109: return "a program's GPU context timed out";
                case 119: case 120: return "the card's security processor stopped responding";
                default: return "an NVIDIA error";
            }
        }

        /// <summary>Hardware-level Xid codes, where a failing card is the usual cause.</summary>
        public static bool HardwareXid(int xid) { return xid == 48 || xid == 61 || xid == 62 || xid == 63 || xid == 64 || xid == 74 || xid == 79 || xid == 119 || xid == 120; }

        static IEnumerable<DiagCheck> LogChecks(int days, CancellationToken ct)
        {
            DateTime to = DateTime.Now, from = to.AddDays(-days);
            var read = EventLogSource.Read(from, false, EventsLimits.AnalysisPerLog, true, ct);
            return LogChecks(read.Events, from, to, PcFacts.Read(), days);
        }

        /// <summary>Graphics driver errors and stability problems from already-read events (tested with synthetic events).</summary>
        public static List<DiagCheck> LogChecks(List<LogEvent> events, DateTime from, DateTime to, PcFacts facts, int days)
        {
            var checks = new List<DiagCheck>();
            string span = "the last " + days + " days";

            // Graphics driver errors.
            var resets = events.Where(e => e.Is("Display", 4101)).ToList();
            var nv = events.Where(e => (e.Is("nvlddmkm") || e.Is("amdkmdag") || e.Is("igfx")) && e.IsError).ToList();
            var live = events.Where(e => EventKnowledge.IsGraphicsLiveKernel(e)).ToList();
            var xids = nv.Select(e => Xid(e.Message)).Where(x => x > 0).ToList();
            var g = new DiagCheck(Graphics, "Graphics driver errors") { Id = "gpu.driver-errors", FromLogs = true };
            int total = resets.Count + nv.Count;
            var hw = xids.Where(HardwareXid).Distinct().ToList();
            if (hw.Count > 0) g.Set(CheckStatus.Problem, "The NVIDIA driver logged hardware-level errors in " + span + ".");
            else if (resets.Count >= 5 || nv.Count >= 10) g.Set(CheckStatus.Problem, "The graphics driver crashed or reset often in " + span + ".");
            else if (total > 0 || live.Count > 0) g.Set(CheckStatus.Warning, "The graphics driver had some errors in " + span + ".");
            else g.Set(CheckStatus.Good, "No graphics driver crashes or errors in " + span + ".");
            if (hw.Count > 0) g.Kind = "hardware";
            var seen = resets.Concat(nv).Concat(live).Select(e => e.Time).ToList();
            if (seen.Count > 0) g.LastSeen = seen.Max();
            if (resets.Count > 0) g.Details.Add(resets.Count + " driver reset(s) (the screen goes black and comes back), the last at " + EventAnalyzer.When(resets.Max(e => e.Time), null, to));
            if (nv.Count > 0) g.Details.Add(nv.Count + " error(s) from the graphics driver, the last at " + EventAnalyzer.When(nv.Max(e => e.Time), null, to));
            if (live.Count > 0) g.Details.Add(live.Count + " graphics hang report(s) Windows saved");
            foreach (var grp in xids.GroupBy(x => x).OrderByDescending(x => x.Count()))
                g.Details.Add("Xid " + grp.Key + " x" + grp.Count() + ": " + XidMeaning(grp.Key));
            if (hw.Count > 0)
            {
                g.Advice.Add("If the PC is under warranty, these logs are good evidence for a repair: use Copy report.");
            }
            checks.Add(g);

            // Stability: what the Event viewer found.
            var analysis = EventAnalyzer.Analyze(events, from, to, facts);
            var serious = analysis.Incidents.Where(i => i.Importance == Importance.Serious || i.Importance == Importance.WorthALook).ToList();
            var map = new[]
            {
                Tuple.Create("crash", "Blue screen crashes"), Tuple.Create("freeze", "Freezes or forced power-offs"), Tuple.Create("power-loss", "Stops without a shutdown"),
                Tuple.Create("hardware", "Hardware errors (WHEA)"), Tuple.Create("thermal", "Overheating shutdowns"), Tuple.Create("disk", "Disk errors"),
                Tuple.Create("memory", "Low memory"), Tuple.Create("memory-test", "Memory test results"),
            };
            foreach (var m in map)
            {
                var list = serious.Where(i => i.Kind == m.Item1).ToList();
                var c = new DiagCheck(m.Item1 == "disk" ? Storage : m.Item1 == "memory" || m.Item1 == "memory-test" ? Memory : Stability, m.Item2) { Id = "log." + m.Item1, FromLogs = true };
                if (list.Count == 0)
                {
                    if (m.Item1 == "memory-test") continue;
                    checks.Add(c.Set(CheckStatus.Good, "None in " + span + "."));
                    continue;
                }
                int n = list.Sum(i => i.Count);
                c.LastSeen = list.Max(i => i.LastTime ?? i.Time);
                // One stop with no crash record is most often a power cut or the reset button: worth a look, not a proven fault.
                bool bad = list.Any(i => i.Importance == Importance.Serious) && !(m.Item1 == "power-loss" && n == 1);
                c.Set(bad ? CheckStatus.Problem : CheckStatus.Warning, list.Count == 1 ? list[0].Headline ?? list[0].Title : n + " in " + span + ".");
                if (list.Count > 1) foreach (var i in list.Take(4)) c.Details.Add(EventAnalyzer.When(i.LastTime ?? i.Time, null, to) + ": " + i.Title);
                // Stops get the "It could be" list instead of the same advice as running text.
                if (m.Item1 != "power-loss" && m.Item1 != "freeze" && m.Item1 != "thermal") foreach (string s in list.SelectMany(i => i.Steps).Distinct().Take(3)) c.Advice.Add(s);
                checks.Add(c);
            }
            checks.Add(DeepTests.AppCrashes(events, days));
            // The Windows Memory Diagnostic the person ran after a restart: a pass is worth showing too.
            var passed = events.Where(e => e.Is(EventKnowledge.MemoryDiagnostics, 1201, 1202)).OrderByDescending(e => e.Time).FirstOrDefault();
            if (passed != null && !checks.Any(k => k.Id == "log.memory-test"))
                checks.Add(new DiagCheck(Memory, "Windows Memory Diagnostic") { Id = "log.memory-test", FromLogs = true, LastSeen = passed.Time }.Set(CheckStatus.Good, "It found no errors on " + EventAnalyzer.When(passed.Time, null, to) + "."));
            // The processor was slowed by its firmware (heat or power), Kernel-Processor-Power 37.
            var slowed = events.Where(e => e.Is("Microsoft-Windows-Kernel-Processor-Power", 37)).ToList();
            if (slowed.Count > 0)
            {
                // Windows logs one event per thread, so one slowdown on a 20-thread processor is 20 events within seconds.
                int times = 1;
                var order = slowed.Select(e => e.Time).OrderBy(x => x).ToList();
                for (int i = 1; i < order.Count; i++) if ((order[i] - order[i - 1]).TotalMinutes > 1) times++;
                var c = new DiagCheck(Processor, "Slowed by firmware") { Id = "cpu.slowed", FromLogs = true, LastSeen = order.Last() };
                c.Set(times >= 3 ? CheckStatus.Warning : CheckStatus.Info, "The PC's own firmware held the processor back " + (times == 1 ? "once" : times + " times") + " in " + span + ".");
                if (slowed.Count > times) c.Details.Add("Windows logged " + slowed.Count + " events, one for each processor thread each time.");
                checks.Add(c);
            }
            return checks;
        }

        // ------------------------------------------------------------------ devices

        static DiagCheck DeviceCheck()
        {
            var c = new DiagCheck(Devices, "Devices and drivers") { Id = "devices" };
            var bad = Wmi("SELECT Name, ConfigManagerErrorCode, PNPClass, HardwareID, CompatibleID FROM Win32_PnPEntity WHERE ConfigManagerErrorCode <> 0")
                .Where(d => Lng(d, "ConfigManagerErrorCode") != 45 && Lng(d, "ConfigManagerErrorCode") != 22).ToList();
            if (bad.Count == 0) return c.Set(CheckStatus.Good, "Every connected device has a working driver.");
            bool serious = bad.Any(d => { long k = Lng(d, "ConfigManagerErrorCode"); return k == 43 || k == 10 || k == 31 || k == 39; });
            Func<ManagementBaseObject, string> label = d => Str(d, "Name").Length > 0 ? Str(d, "Name") : "Unknown device";
            c.Set(serious ? CheckStatus.Warning : CheckStatus.Info, bad.Count == 1 ? label(bad[0]) + ": " + DeviceCode(Lng(bad[0], "ConfigManagerErrorCode")) + "." : bad.Count + " devices have a problem.");
            // A device that never answered over USB has no real id to look a driver up with, and a driver is not what it needs.
            foreach (var d in bad.Where(d => !Str(d, "Name").StartsWith("Unknown USB Device", StringComparison.OrdinalIgnoreCase))) { c.HardwareIds.AddRange(Strs(d, "HardwareID")); c.HardwareIds.AddRange(Strs(d, "CompatibleID")); }
            if (bad.Any(d => IsRazer(label(d), Strs(d, "HardwareID"))))
                c.Advice.Add("This looks like a part of Razer's own software. Repairing or reinstalling Razer Synapse usually puts its driver back.");
            if (bad.Count == 1) { string id = Strs(bad[0], "HardwareID").FirstOrDefault(); if (id != null) c.Details.Add("Hardware id: " + id); }
            else foreach (var d in bad.Take(12)) c.Details.Add(label(d) + ": " + DeviceCode(Lng(d, "ConfigManagerErrorCode")));
            if (bad.Any(d => Str(d, "Name").StartsWith("Unknown USB Device", StringComparison.OrdinalIgnoreCase)))
                c.Advice.Add("\"Unknown USB Device\" means something plugged in over USB did not answer. Unplug it and try another port or cable; a hub or dock is a common cause.");
            return c;
        }

        /// <summary>Razer's virtual devices are named "Rz..." and its hardware has USB vendor 1532.</summary>
        public static bool IsRazer(string name, IEnumerable<string> hardwareIds)
        {
            return (name ?? "").StartsWith("RzVirt", StringComparison.OrdinalIgnoreCase) || (name ?? "").StartsWith("Razer", StringComparison.OrdinalIgnoreCase)
                || hardwareIds.Any(h => h.IndexOf("VID_1532", StringComparison.OrdinalIgnoreCase) >= 0);
        }

        static string[] Strs(ManagementBaseObject m, string p) { try { return m[p] as string[] ?? new string[0]; } catch (Exception) { return new string[0]; } }

        // ------------------------------------------------------------------ storage

        static IEnumerable<DiagCheck> StorageChecks()
        {
            var checks = new List<DiagCheck>();
            const string scope = @"root\Microsoft\Windows\Storage";
            foreach (var d in Wmi("SELECT ObjectId, FriendlyName, MediaType, HealthStatus, Size, BusType FROM MSFT_PhysicalDisk", scope))
            {
                string name = Str(d, "FriendlyName");
                var c = new DiagCheck(Storage, name.Length > 0 ? name : "Drive");
                long health = Lng(d, "HealthStatus"), size = Lng(d, "Size");
                if (health == 2) { c.Set(CheckStatus.Problem, "Windows reports this drive as unhealthy."); c.Advice.Add("Back up your files now; the drive may be failing."); }
                else if (health == 1) { c.Set(CheckStatus.Warning, "Windows reports a warning for this drive."); c.Advice.Add("Back up your files and check the drive with its maker's tool."); }
                else c.Set(CheckStatus.Good, "Windows reports this drive healthy.");
                if (size > 0) c.Details.Add(N(size / 1e9) + " GB");
                try
                {
                    string q = "ASSOCIATORS OF {MSFT_PhysicalDisk.ObjectId=\"" + Str(d, "ObjectId").Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"} WHERE ResultClass = MSFT_StorageReliabilityCounter";
                    var rc = Wmi(q, scope).FirstOrDefault();
                    if (rc != null)
                    {
                        long temp = Lng(rc, "Temperature"), wear = Lng(rc, "Wear"), hours = Lng(rc, "PowerOnHours"), rerr = Lng(rc, "ReadErrorsUncorrected");
                        if (temp > 0) c.Details.Add("Temperature " + temp + " °C");
                        if (wear >= 0) c.Details.Add("Wear " + wear + "% of its rated life");
                        if (hours > 0) c.Details.Add("Powered on for " + hours.ToString("N0", CultureInfo.CurrentCulture) + " hours");
                        if (rerr > 0) { c.Details.Add(rerr + " read errors it could not correct"); if (c.Status == CheckStatus.Good) c.Status = CheckStatus.Warning; c.Advice.Add("Uncorrected read errors mean some data could not be read. Back up and keep an eye on it."); }
                        if (wear >= 90) { c.Status = CheckStatus.Problem; c.Advice.Add("The drive is near the end of its rated life; plan to replace it."); }
                        else if (wear >= 70 && c.Status == CheckStatus.Good) { c.Status = CheckStatus.Warning; c.Advice.Add("The drive has used most of its rated life."); }
                        if (temp >= 70 && c.Status == CheckStatus.Good) { c.Status = CheckStatus.Warning; c.Advice.Add("The drive is running hot."); }
                    }
                    else c.Details.Add("Wear and temperature need administrator rights to read.");
                }
                catch (Exception) { }
                checks.Add(c);
            }
            foreach (var di in DriveInfo.GetDrives())
            {
                try
                {
                    if (di.DriveType != DriveType.Fixed || !di.IsReady || di.TotalSize <= 0) continue;
                    double free = di.AvailableFreeSpace * 100.0 / di.TotalSize;
                    if (free >= 10) continue;
                    var c = new DiagCheck(Storage, "Drive " + di.Name.TrimEnd('\\', ':')).Set(free < 5 ? CheckStatus.Warning : CheckStatus.Info,
                        "Only " + N(di.AvailableFreeSpace / 1e9, "0.0") + " GB free (" + N(free) + "%).");
                    c.Advice.Add("A nearly full drive slows Windows and can make updates fail. Repair & tools > Clean temporary files can help.");
                    checks.Add(c);
                }
                catch (Exception) { }
            }
            if (checks.Count == 0) checks.Add(new DiagCheck(Storage, "Drives").Set(CheckStatus.Skipped, "Drive health could not be read."));
            return checks;
        }

        // ------------------------------------------------------------------ battery

        /// <summary>Battery health from its designed and current full capacity (mWh). Null when there is no battery.</summary>
        public static DiagCheck BatteryVerdict(long designed, long full, long cycles)
        {
            if (designed <= 0 || full <= 0) return null;
            double health = full * 100.0 / designed;
            var c = new DiagCheck(Battery, "Battery health");
            string s = "Holds " + N(Math.Min(health, 100)) + "% of its original charge (" + N(full / 1000.0, "0.0") + " of " + N(designed / 1000.0, "0.0") + " Wh).";
            if (health < 50) c.Set(CheckStatus.Problem, s).Advice.Add("The battery is badly worn. A swollen or worn battery can also cause shutdowns under load; consider replacing it.");
            else if (health < 70) c.Set(CheckStatus.Warning, s).Advice.Add("The battery is noticeably worn. Many laptop apps (Razer Synapse's battery health optimizer, for example) can cap charging at about 80% to slow this down.");
            else c.Set(CheckStatus.Good, s);
            if (cycles > 0) c.Details.Add(cycles + " charge cycles");
            return c;
        }

        static DiagCheck BatteryCheck()
        {
            if (!Wmi("SELECT Name FROM Win32_Battery").Any()) return null;
            long designed = Wmi("SELECT DesignedCapacity FROM BatteryStaticData", @"root\wmi").Select(m => Lng(m, "DesignedCapacity")).FirstOrDefault();
            long full = Wmi("SELECT FullChargedCapacity FROM BatteryFullChargedCapacity", @"root\wmi").Select(m => Lng(m, "FullChargedCapacity")).FirstOrDefault();
            long cycles = Wmi("SELECT CycleCount FROM BatteryCycleCount", @"root\wmi").Select(m => Lng(m, "CycleCount")).FirstOrDefault();
            return BatteryVerdict(designed, full, cycles) ?? new DiagCheck(Battery, "Battery health").Set(CheckStatus.Skipped, "The battery does not report its capacity.");
        }

        // ------------------------------------------------------------------ memory

        /// <summary>
        /// Writes patterns into <paramref name="mb"/> MB of this program's memory and reads them back. Returns the number of wrong values.
        /// Only finds faults in the memory Windows happens to give this program; Windows Memory Diagnostic tests all of it.
        /// </summary>
        public static long PatternTest(int mb, CancellationToken ct, out int testedMb)
        {
            const int chunkLongs = 8 * 1024 * 1024; // 64 MB
            const long Golden = unchecked((long)0x9E3779B97F4A7C15UL);
            var chunks = new List<long[]>();
            testedMb = 0;
            try
            {
                for (int i = 0; i < mb / 64 && !ct.IsCancellationRequested; i++) { chunks.Add(new long[chunkLongs]); testedMb += 64; }
            }
            catch (OutOfMemoryException) { }
            long errors = 0;
            ulong[] patterns = { 0x5555555555555555UL, 0xAAAAAAAAAAAAAAAAUL, 0UL, ulong.MaxValue };
            for (int pass = 0; pass <= patterns.Length && !ct.IsCancellationRequested; pass++)
            {
                // Passes 0-3: fixed bit patterns; pass 4: each value holds its own address (catches address-line faults).
                long errs = 0;
                Parallel.For(0, chunks.Count, new ParallelOptions { CancellationToken = CancellationToken.None }, ci =>
                {
                    var a = chunks[ci];
                    long baseIdx = (long)ci * chunkLongs;
                    if (pass < patterns.Length) { long p = unchecked((long)patterns[pass]); for (int k = 0; k < a.Length; k++) a[k] = p; }
                    else for (int k = 0; k < a.Length; k++) a[k] = unchecked((baseIdx + k) * Golden);
                    Thread.MemoryBarrier();
                    long local = 0;
                    if (pass < patterns.Length) { long p = unchecked((long)patterns[pass]); for (int k = 0; k < a.Length; k++) if (a[k] != p) local++; }
                    else for (int k = 0; k < a.Length; k++) if (a[k] != unchecked((baseIdx + k) * Golden)) local++;
                    Interlocked.Add(ref errs, local);
                });
                errors += errs;
            }
            chunks.Clear();
            GC.Collect();
            return errors;
        }

        static DiagCheck MemoryTest(int mb, CancellationToken ct)
        {
            var c = new DiagCheck(Memory, "Memory test") { Id = "mem.test" };
            if (mb <= 0) return c.Set(CheckStatus.Skipped, "Not run.");
            var os = Wmi("SELECT FreePhysicalMemory FROM Win32_OperatingSystem").FirstOrDefault();
            long freeMb = os == null ? 0 : Lng(os, "FreePhysicalMemory") / 1024;
            if (freeMb > 0) mb = (int)Math.Min(mb, freeMb / 4);
            if (mb < 64) return c.Set(CheckStatus.Skipped, "Too little free memory to test right now.");
            var watch = Stopwatch.StartNew();
            int tested;
            long errors = PatternTest(mb, ct, out tested);
            if (ct.IsCancellationRequested) return c.Set(CheckStatus.Skipped, "Stopped.");
            c.Details.Add("Wrote and checked " + N(tested / 1024.0, "0.0") + " GB five times in " + N(watch.Elapsed.TotalSeconds, "0.0") + " s");
            if (errors > 0)
            {
                c.Set(CheckStatus.Problem, errors.ToString("N0", CultureInfo.CurrentCulture) + " values came back wrong. The memory is not reliable.");
                c.Advice.Add("Faulty memory causes crashes that look like graphics or driver problems.");
            }
            else
            {
                c.Set(CheckStatus.Good, "No errors in the memory tested.");
                c.Advice.Add("This quick test only covers part of the memory. Choose \"Most free memory\" at the top for a longer one.");
            }
            return c;
        }

        // ------------------------------------------------------------------ processor

        static readonly byte[] CpuBlock = Enumerable.Range(0, 1 << 16).Select(i => (byte)(i * 31 + (i >> 8))).ToArray();

        /// <summary>The reference result of one unit of processor work (SHA-256 chained 64 times over a fixed block).</summary>
        public static string CpuWork()
        {
            using (var sha = SHA256.Create())
            {
                byte[] h = sha.ComputeHash(CpuBlock);
                var buf = (byte[])CpuBlock.Clone();
                for (int i = 0; i < 64; i++) { Buffer.BlockCopy(h, 0, buf, (i * 32) % (buf.Length - 32), 32); h = sha.ComputeHash(buf); }
                double x = 1.0;
                for (int i = 1; i < 20000; i++) x = Math.Sqrt(x * i + 1.0) / 1.0001 + Math.Sin(i);
                return Convert.ToBase64String(h) + x.ToString("R", CultureInfo.InvariantCulture);
            }
        }

        public sealed class CpuResult { public long Units, Errors; public double StartPerf = double.NaN, MinPerf = double.NaN, EndPerf = double.NaN; public int Threads; public PowerState Power; }

        /// <summary>Loads every logical processor for <paramref name="seconds"/>, checking every result against the reference.</summary>
        public static CpuResult CpuStress(int seconds, CancellationToken ct, Action<int> tick = null)
        {
            var r = new CpuResult { Threads = Environment.ProcessorCount };
            PerformanceCounter perf = null;
            try { perf = new PerformanceCounter("Processor Information", "% Processor Performance", "_Total"); perf.NextValue(); } catch (Exception) { perf = null; }
            var stop = DateTime.UtcNow.AddSeconds(seconds);
            long units = 0, errors = 0;
            var threads = Enumerable.Range(0, r.Threads).Select(i => new Thread(() =>
            {
                var right = DeepTests.Worker(i);
                while (DateTime.UtcNow < stop && !ct.IsCancellationRequested)
                {
                    if (!right()) Interlocked.Increment(ref errors);
                    Interlocked.Increment(ref units);
                }
            }) { IsBackground = true, Priority = ThreadPriority.BelowNormal }).ToList();
            threads.ForEach(t => t.Start());
            int elapsed = 0;
            var perfs = new List<double>();
            var power = PowerState.Read(false);
            while (threads.Any(t => t.IsAlive))
            {
                Thread.Sleep(1000);
                elapsed++;
                if (tick != null) tick(Math.Min(elapsed, seconds));
                if (perf != null && elapsed >= 2) try { perfs.Add(perf.NextValue()); } catch (Exception) { }
                // Unplugged at any moment, or draining while plugged in, explains a slowdown.
                if (elapsed % 5 == 0 && power.HasBattery)
                {
                    var now = PowerState.Read();
                    power.DrainMw = Math.Max(power.DrainMw, now.DrainMw);
                    if (now.PluggedIn == false) power.PluggedIn = false;
                }
            }
            if (perf != null) perf.Dispose();
            r.Units = units; r.Errors = errors; r.Power = power;
            if (perfs.Count >= 3)
            {
                r.StartPerf = perfs.Take(3).Average();
                r.EndPerf = perfs.Skip(Math.Max(0, perfs.Count - 3)).Average();
                r.MinPerf = perfs.Min();
            }
            return r;
        }

        static DiagCheck CpuTest(int seconds, CancellationToken ct, Action<int> tick)
        {
            var c = new DiagCheck(Processor, "Load test") { Id = "cpu.load" };
            if (seconds <= 0) return c.Set(CheckStatus.Skipped, "Not run.");
            var r = CpuStress(seconds, ct, tick);
            if (ct.IsCancellationRequested) return c.Set(CheckStatus.Skipped, "Stopped.");
            return CpuVerdict(c, r, seconds);
        }

        public static DiagCheck CpuVerdict(DiagCheck c, CpuResult r, int seconds)
        {
            c.Power = r.Power;
            c.Details.Add(r.Threads + " threads for " + seconds + " s, " + r.Units.ToString("N0", CultureInfo.CurrentCulture) + " calculations checked");
            if (r.Errors > 0)
            {
                c.Set(CheckStatus.Problem, r.Errors + " calculation(s) gave a wrong answer under load. The processor or memory is unstable.");
                c.Kind = "errors";
                c.Advice.Add("Wrong answers under load cause random crashes.");
                return c;
            }
            c.Set(CheckStatus.Good, "Every calculation was correct under full load.");
            if (!double.IsNaN(r.StartPerf))
            {
                c.Details.Add("Speed: " + N(r.StartPerf) + "% of base at the start, " + N(r.EndPerf) + "% at the end (lowest " + N(r.MinPerf) + "%)");
                c.Metric = N(r.EndPerf) + "% of base speed";
                if (r.EndPerf < r.StartPerf * 0.7 || r.EndPerf < 70)
                {
                    c.Kind = "slow";
                    c.SlowFromStart = r.EndPerf >= r.StartPerf * 0.85;
                    c.Set(CheckStatus.Warning, c.SlowFromStart ? "Every calculation was correct, but the processor only ran at about " + N(r.EndPerf) + "% of its base speed, from the first seconds on."
                        : "Every calculation was correct, but the processor slowed from " + N(r.StartPerf) + "% to " + N(r.EndPerf) + "% of its base speed during the test.");
                }
            }
            return c;
        }

        /// <summary>A sample report for screenshots and the demo: a gaming laptop whose graphics card is failing.</summary>
        public static DiagReport Sample(DateTime now)
        {
            var r = new DiagReport { Started = now.AddMinutes(-1), Took = TimeSpan.FromSeconds(52) };
            var o = new DiagCheck(Overview, "Hardware").Set(CheckStatus.Info, "Gaming laptop");
            o.Details.Add("Memory: 64.0 GB"); o.Details.Add("Graphics: NVIDIA GeForce RTX 3080 Ti Laptop GPU");
            r.Checks.Add(o);
            r.Checks.Add(new DiagCheck(Graphics, "NVIDIA GeForce RTX 3080 Ti Laptop GPU").Set(CheckStatus.Good, "Windows reports it working normally."));
            var g = new DiagCheck(Graphics, "Graphics driver errors") { Id = "gpu.driver-errors", Kind = "hardware", FromLogs = true, LastSeen = now.AddDays(-6) }.Set(CheckStatus.Problem, "The NVIDIA driver logged hardware-level errors in the last 30 days.");
            g.Details.Add("7 driver reset(s) (the screen goes black and comes back)");
            g.Details.Add("Xid 79 x2: " + XidMeaning(79));
            r.Checks.Add(g);
            r.Checks.Add(SensorCheck(new GpuSample { Name = "NVIDIA GeForce RTX 3080 Ti Laptop GPU", TempC = 52, PowerW = 18, ClockMhz = 210, Util = 2, PcieGen = 1, PcieGenMax = 4, PcieWidth = 16, PcieWidthMax = 16, Driver = "610.88" }, false));
            r.Checks.Add(new DiagCheck(Stability, "Blue screen crashes").Set(CheckStatus.Good, "None in the last 30 days."));
            r.Checks.Add(new DiagCheck(Memory, "Memory test").Set(CheckStatus.Good, "No errors in the memory tested."));
            var stop = new DiagCheck(Stability, "Stops without a shutdown") { Id = "log.power-loss", FromLogs = true, LastSeen = now.AddDays(-6) }.Set(CheckStatus.Warning, "The PC stopped without shutting down. Windows recorded no crash: most likely a power cut, a reset, or a hard freeze.");
            r.Checks.Add(stop);
            var power = new PowerState { HasBattery = true, PluggedIn = true, Percent = 98, DrainMw = 0, Mode = PowerMode.Balanced };
            r.Checks.Add(CpuVerdict(new DiagCheck(Processor, "Load test") { Id = "cpu.load" }, new CpuResult { Threads = 20, Units = 72798, StartPerf = 62, EndPerf = 60, MinPerf = 60, Power = power }, 30));
            var dev = new DiagCheck(Devices, "Devices and drivers") { Id = "devices" }.Set(CheckStatus.Info, "Virtual device: " + DeviceCode(28) + ".");
            dev.HardwareIds.Add(@"ROOT\VIRTUAL");
            r.Checks.Add(dev);
            r.Context = new DiagContext { Power = power, Maker = "Razer", GraphicsNames = { "NVIDIA GeForce RTX 3080 Ti Laptop GPU" } };
            r.Checks.Add(BatteryVerdict(80000, 52000, 410));
            r.Checks.AddRange(GpuTest.Verdict(new GpuTestResult { Name = "NVIDIA GeForce RTX 3080 Ti Laptop GPU", MathChecked = 9400000000, MathRate = 6100, MathFirst = 6150, MathLast = 6080, MemoryMb = 13312, MemoryRounds = 48, MemoryErrors = 214, MemoryGbPerSecond = 390, Frames = 21400, FramesChecked = 860, Fps = 396, FpsFirst = 401, FpsLast = 392 },
                new List<GpuSample> { new GpuSample { Name = "GPU", TempC = 78, PowerW = 148, Util = 99 } }, new GpuScore { At = now.AddDays(-20).ToString("o", CultureInfo.InvariantCulture), Fps = 402, Math = 6120, Memory = 392 }));
            var heard = new AudioResult { Output = "Speakers", Input = "Microphone array", Outputs = { "Speakers", "Headphones" }, Inputs = { "Microphone array" }, OutputFormat = "2 channels, 48 kHz", InputFormat = "2 channels, 48 kHz", Volume = 0.4, MicVolume = 0.8, Voice = 0.06, Floor = 0.001 };
            heard.Channels.Add(new AudioChannel { Name = "Left", Frequency = 440, Sent = 0.1, Picked = 0.02, Quiet = 0.0001, Heard = Heard.Clear });
            heard.Channels.Add(new AudioChannel { Name = "Right", Frequency = 570, Sent = 0.1, Picked = 0.0001, Quiet = 0.0001, Heard = Heard.Nothing });
            r.Checks.AddRange(AudioTest.Verdict(heard));
            var areas = r.Checks.Select(c => c.Area).Distinct().ToList();
            r.Checks = r.Checks.OrderBy(c => areas.IndexOf(c.Area)).ThenBy(c => c.Status).ToList();
            r.IsPc = true;
            DiagCauses.Apply(r, r.Context, null, now);
            return r;
        }

        // ------------------------------------------------------------------ graphics watch

        /// <summary>The worst values of a set of samples for one card (highest temperature, any slowdown, narrowest PCIe link under load).</summary>
        public static GpuSample Worst(IEnumerable<GpuSample> samples)
        {
            var list = samples.ToList();
            if (list.Count == 0) return null;
            var w = new GpuSample { Index = list[0].Index, Name = list[0].Name, Driver = list[0].Driver };
            Func<Func<GpuSample, double>, double> max = f => { var v = list.Select(f).Where(x => !double.IsNaN(x)).ToList(); return v.Count == 0 ? double.NaN : v.Max(); };
            w.TempC = max(s => s.TempC); w.PowerW = max(s => s.PowerW); w.Util = max(s => s.Util); w.ClockMhz = max(s => s.ClockMhz); w.MemUsedMb = max(s => s.MemUsedMb);
            w.HwSlowdown = list.Any(s => s.HwSlowdown); w.HwThermal = list.Any(s => s.HwThermal); w.HwPowerBrake = list.Any(s => s.HwPowerBrake);
            w.SwThermal = list.Any(s => s.SwThermal); w.SwPower = list.Any(s => s.SwPower);
            var loaded = list.Where(s => s.Util >= 50 && s.PcieWidth > 0).ToList();
            var link = loaded.Count > 0 ? loaded.OrderBy(s => s.PcieWidth).First() : list[0];
            w.PcieGen = link.PcieGen; w.PcieGenMax = link.PcieGenMax; w.PcieWidth = loaded.Count > 0 ? link.PcieWidth : 0; w.PcieWidthMax = link.PcieWidthMax;
            return w;
        }

        /// <summary>Judges a watch of the graphics card: the worst sample, how busy it got, and whether contact with it was lost.</summary>
        public static List<DiagCheck> WatchVerdict(List<GpuSample> samples, int lostAt, string lostError, TimeSpan length, int newResets)
        {
            var checks = new List<DiagCheck>();
            foreach (var card in samples.GroupBy(s => s.Index))
            {
                var w = Worst(card);
                var busy = card.Where(s => s.Util >= 50).ToList();
                var c = SensorCheck(w, busy.Count > 0);
                c.Name = w.Name + " under load";
                c.Details.Insert(0, "Watched " + EventAnalyzer.Duration(length) + "; busy (50%+) for " + busy.Count + " of " + card.Count() + " samples");
                if (busy.Count == 0)
                {
                    if (c.Status == CheckStatus.Good) c.Status = CheckStatus.Info;
                    c.Summary = "The card was never busy, so this says little. Start a game or a 3D benchmark while watching.";
                }
                else
                {
                    var clocks = busy.Select(s => s.ClockMhz).Where(x => !double.IsNaN(x)).ToList();
                    if (clocks.Count > 3) c.Details.Add("Clock while busy: " + N(clocks.Min()) + "-" + N(clocks.Max()) + " MHz");
                }
                checks.Add(c);
            }
            if (lostAt >= 0)
            {
                var c = new DiagCheck(Graphics, "Contact with the card").Set(CheckStatus.Problem, "Contact with the graphics card was lost after " + lostAt + " seconds.");
                if (!string.IsNullOrEmpty(lostError)) c.Details.Add(lostError.Length > 300 ? lostError.Substring(0, 300) : lostError);
                c.Advice.Add("A card that drops out under load is the strongest sign of failing hardware, overheating or a power problem. If it happens again with stock settings and the original charger, it needs service.");
                checks.Add(c);
            }
            if (newResets > 0)
            {
                var c = new DiagCheck(Graphics, "Driver resets during the watch").Set(CheckStatus.Problem, "The graphics driver reset " + newResets + " time(s) while watching.");
                c.Advice.Add("Resets under load with stock settings and a clean driver point to the card, its cooling or its power.");
                checks.Add(c);
            }
            return checks;
        }

        /// <summary>
        /// Watches every NVIDIA card for <paramref name="seconds"/> (one sample a second) while the user plays or runs a benchmark,
        /// and counts driver resets logged during the watch. Read-only.
        /// </summary>
        public static DiagReport WatchGpu(int seconds, CancellationToken ct, Action<string, int> progress)
        {
            var r = new DiagReport { Started = DateTime.Now };
            var watch = Stopwatch.StartNew();
            string smi = NvidiaSmi();
            if (smi == null)
            {
                r.Checks.Add(new DiagCheck(Graphics, "Watch").Set(CheckStatus.Skipped, "Watching needs an NVIDIA card and nvidia-smi (it comes with the NVIDIA driver)."));
                return r;
            }
            var samples = new List<GpuSample>();
            int lostAt = -1;
            string lostError = null;
            for (int t = 0; t < seconds && !ct.IsCancellationRequested; t++)
            {
                var tickStart = Stopwatch.StartNew();
                string error;
                string text = RunSmi(smi, out error, 10000);
                var got = text == null ? new List<GpuSample>() : ParseSmi(text);
                if (got.Count == 0) { if (lostAt < 0) { lostAt = t; lostError = error; } }
                samples.AddRange(got);
                var hottest = got.Where(g => !double.IsNaN(g.TempC)).OrderByDescending(g => g.Util).FirstOrDefault();
                if (progress != null) progress(hottest == null ? "No answer from the card" : hottest.Name + ": " + N(hottest.TempC) + " °C, " + N(hottest.Util) + "% busy, " + N(hottest.ClockMhz) + " MHz", t * 100 / seconds);
                int wait = 1000 - (int)tickStart.ElapsedMilliseconds;
                if (wait > 0) ct.WaitHandle.WaitOne(wait);
            }
            r.Cancelled = ct.IsCancellationRequested;
            int resets = 0;
            try { resets = EventLogSource.Read(r.Started, false, 500, false, CancellationToken.None).Events.Count(e => e.Is("Display", 4101) || ((e.Is("nvlddmkm")) && e.IsError)); } catch (Exception) { }
            r.Took = watch.Elapsed;
            r.Checks.AddRange(WatchVerdict(samples, lostAt, lostError, r.Took, resets));
            if (r.Checks.Count == 0) r.Checks.Add(new DiagCheck(Graphics, "Watch").Set(CheckStatus.Skipped, "No samples were taken."));
            return r;
        }
    }
}
