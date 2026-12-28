using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using TweakBench.Core;

namespace TweakBench.Tools
{
    /// <summary>The longer processor and memory tests: every thread together, then each core alone, and patterns through most of the free memory.</summary>
    public static class DeepTests
    {
        [DllImport("kernel32.dll")] static extern IntPtr GetCurrentThread();
        [DllImport("kernel32.dll")] static extern UIntPtr SetThreadAffinityMask(IntPtr thread, UIntPtr mask);

        [StructLayout(LayoutKind.Sequential)]
        struct MemoryStatus { public uint Length, Load; public ulong TotalPhys, AvailPhys, TotalPage, AvailPage, TotalVirtual, AvailVirtual, AvailExtended; }
        [DllImport("kernel32.dll")] static extern bool GlobalMemoryStatusEx(ref MemoryStatus s);

        /// <summary>Free and total memory in MB, or zeros when Windows does not say.</summary>
        public static void Memory(out long freeMb, out long totalMb)
        {
            freeMb = totalMb = 0;
            try
            {
                var s = new MemoryStatus { Length = (uint)Marshal.SizeOf(typeof(MemoryStatus)) };
                if (GlobalMemoryStatusEx(ref s)) { freeMb = (long)(s.AvailPhys >> 20); totalMb = (long)(s.TotalPhys >> 20); }
            }
            catch (Exception) { }
        }

        /// <summary>What stays free for Windows and other programs: a tenth of the memory, at least 2 GB.</summary>
        public static long ReserveMb(long totalMb) { return Math.Max(2048, totalMb / 10); }

        // ------------------------------------------------------------------ processor: a memory-heavy calculation beside the hashing one

        const int FftSize = 1 << 15;
        static readonly double[] Twiddle = Enumerable.Range(0, FftSize).Select(i => i % 2 == 0 ? Math.Cos(Math.PI * i / FftSize) : -Math.Sin(Math.PI * (i - 1) / FftSize)).ToArray();

        /// <summary>
        /// One unit of floating point work that fills the core's caches: a Fourier transform there and back over fixed numbers. Returns a
        /// fingerprint of the exact result, which every core must agree on.
        /// </summary>
        public static long FftWork(double[] buffer = null)
        {
            var a = buffer ?? new double[FftSize * 2];
            uint x = 2463534242;
            for (int i = 0; i < a.Length; i++) { unchecked { x ^= x << 13; x ^= x >> 17; x ^= x << 5; } a[i] = x / 4294967296.0 - 0.5; }
            Transform(a, 1);
            Transform(a, -1);
            long h = 1469598103934665603;
            unchecked { for (int i = 0; i < a.Length; i++) h = (h ^ BitConverter.DoubleToInt64Bits(a[i])) * 1099511628211; }
            return h;
        }

        static void Transform(double[] a, int sign)
        {
            const int n = FftSize;
            for (int i = 1, j = 0; i < n; i++)
            {
                int bit = n >> 1;
                for (; (j & bit) != 0; bit >>= 1) j ^= bit;
                j ^= bit;
                if (i < j) { double r = a[2 * i], m = a[2 * i + 1]; a[2 * i] = a[2 * j]; a[2 * i + 1] = a[2 * j + 1]; a[2 * j] = r; a[2 * j + 1] = m; }
            }
            for (int len = 2; len <= n; len <<= 1)
            {
                int half = len / 2, step = n / len;
                for (int i = 0; i < n; i += len)
                    for (int k = 0; k < half; k++)
                    {
                        double wr = Twiddle[2 * k * step], wi = sign * Twiddle[2 * k * step + 1];
                        int p = 2 * (i + k), q = p + len;
                        double r = a[q] * wr - a[q + 1] * wi, m = a[q] * wi + a[q + 1] * wr;
                        a[q] = a[p] - r; a[q + 1] = a[p + 1] - m; a[p] += r; a[p + 1] += m;
                    }
            }
            if (sign < 0) for (int i = 0; i < a.Length; i++) a[i] /= n;
        }

        static readonly Lazy<long> FftExpected = new Lazy<long>(() => FftWork());
        static readonly Lazy<string> HashExpected = new Lazy<string>(Diagnostics.CpuWork);

        public sealed class CoreResult
        {
            /// <summary>How many logical processors were tested one at a time, and how long each.</summary>
            public int Tested;
            public double SecondsEach;
            public long Units;
            /// <summary>Wrong answers by logical processor number.</summary>
            public Dictionary<int, long> Errors = new Dictionary<int, long>();
        }

        /// <summary>
        /// Runs each logical processor alone for its share of <paramref name="seconds"/>. A core working alone runs at its highest speed, which is
        /// where an unstable undervolt or curve optimizer setting shows, and the wrong answer names the core.
        /// </summary>
        public static CoreResult CoreByCore(int seconds, CancellationToken ct, Action<int, int> tick = null)
        {
            // An affinity mask covers one group of 64; PCs with more threads test the first group.
            int count = Math.Min(64, Environment.ProcessorCount);
            var r = new CoreResult { SecondsEach = Math.Max(1.0, seconds / (double)count) };
            string hash = HashExpected.Value;
            long fft = FftExpected.Value;
            for (int core = 0; core < count && !ct.IsCancellationRequested; core++)
            {
                if (tick != null) tick(core, count);
                int c = core;
                long errors = 0, units = 0;
                bool pinned = false;
                var t = new Thread(() =>
                {
                    try { pinned = SetThreadAffinityMask(GetCurrentThread(), (UIntPtr)(1UL << c)) != UIntPtr.Zero; } catch (Exception) { }
                    if (!pinned) return;
                    var buffer = new double[FftSize * 2];
                    var clock = Stopwatch.StartNew();
                    while (clock.Elapsed.TotalSeconds < r.SecondsEach && !ct.IsCancellationRequested)
                    {
                        if (Diagnostics.CpuWork() != hash) errors++;
                        if (FftWork(buffer) != fft) errors++;
                        units += 2;
                    }
                }) { IsBackground = true };
                t.Start();
                t.Join();
                if (!pinned) continue;
                r.Tested++;
                r.Units += units;
                if (errors > 0) r.Errors[c] = errors;
            }
            return r;
        }

        public static DiagCheck CoreVerdict(CoreResult r)
        {
            var c = new DiagCheck(Diagnostics.Processor, "Each core alone") { Id = "cpu.cores" };
            if (r.Tested == 0) return c.Set(CheckStatus.Skipped, "Windows did not let the test choose a core.");
            c.Details.Add(r.Tested + " threads, " + r.SecondsEach.ToString("0", CultureInfo.CurrentCulture) + " s each, " + r.Units.ToString("N0", CultureInfo.CurrentCulture) + " calculations checked");
            if (r.Errors.Count == 0) return c.Set(CheckStatus.Good, "Every core gave correct answers at its highest speed.");
            c.Kind = "errors";
            var bad = r.Errors.Keys.OrderBy(k => k).Select(k => k.ToString(CultureInfo.InvariantCulture)).ToList();
            return c.Set(CheckStatus.Problem, "Wrong answers from thread " + Diagnostics.Join(bad) + " (counted from 0, as in Task Manager). That core is not stable at its highest speed.");
        }

        /// <summary>The unit an all-core worker runs: hashing on even threads, the memory-heavy transform on odd ones. True when it was right.</summary>
        public static Func<bool> Worker(int thread)
        {
            if (thread % 2 == 0) { string hash = HashExpected.Value; return () => Diagnostics.CpuWork() == hash; }
            long fft = FftExpected.Value;
            var buffer = new double[FftSize * 2];
            return () => FftWork(buffer) == fft;
        }

        // ------------------------------------------------------------------ memory

        public sealed class MemoryResult { public long TestedMb, Errors; public int Rounds; public double Seconds; public bool Shortened; }

        /// <summary>
        /// Fills up to <paramref name="mb"/> MB, then keeps writing and checking until <paramref name="seconds"/> have passed (at least one full
        /// round). Each round writes a pattern to all of it, checks it while writing the opposite, and checks that too, so a cell has to hold
        /// both values while its neighbours change. Memory is only taken while <see cref="ReserveMb"/> stays free, so other programs are not pushed out.
        /// </summary>
        public static MemoryResult MemoryTest(long mb, int seconds, CancellationToken ct, Action<string> say = null)
        {
            const int longs = 8 * 1024 * 1024; // 64 MB
            var r = new MemoryResult();
            var chunks = new List<long[]>();
            say = say ?? (s => { });
            try
            {
                long free, total;
                Memory(out free, out total);
                long reserve = ReserveMb(total);
                while ((chunks.Count + 1) * 64L <= mb && !ct.IsCancellationRequested)
                {
                    Memory(out free, out total);
                    if (total > 0 && free - 64 < reserve) { r.Shortened = true; break; }
                    long[] a;
                    try { a = new long[longs]; } catch (OutOfMemoryException) { r.Shortened = true; break; }
                    // Touch every page now: Windows only hands memory over when it is used, and the next free-memory reading must see it.
                    for (int i = 0; i < a.Length; i += 512) a[i] = 1;
                    chunks.Add(a);
                    if (chunks.Count % 16 == 0) say("Reserving memory to test (" + Gb(chunks.Count * 64L) + ")");
                }
                r.TestedMb = chunks.Count * 64L;
                if (chunks.Count == 0) return r;
                ulong[] patterns = { 0x5555555555555555UL, 0UL, 0x3333333333333333UL, 0x0F0F0F0F0F0F0F0FUL, 0UL /* address */, 0UL /* random */ };
                var clock = Stopwatch.StartNew();
                long errors = 0;
                // The passes leave a thread for the app and lower their priority through the pool's share of cores.
                var options = new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount - 1) };
                for (int round = 0; !ct.IsCancellationRequested && (round == 0 || clock.Elapsed.TotalSeconds < seconds); round++)
                {
                    for (int pi = 0; pi < patterns.Length && !ct.IsCancellationRequested; pi++)
                    {
                        if (round > 0 && clock.Elapsed.TotalSeconds >= seconds) break;
                        say("Testing " + Gb(r.TestedMb) + " of memory, round " + (round + 1) + ", pattern " + (pi + 1) + " of " + patterns.Length + (seconds > 0 ? " (" + EventAnalyzer.Duration(clock.Elapsed) + ")" : ""));
                        long fixedValue = unchecked((long)patterns[pi]);
                        bool varying = pi >= 4;
                        // Pattern 5 gives each value its own address, pattern 6 mixes in the round, so every round differs.
                        long salt = pi == 5 ? unchecked((round + 1) * 0x5851F42D4C957F2DL) : 0;
                        Parallel.For(0, chunks.Count, options, ci => { if (!ct.IsCancellationRequested) Write(chunks[ci], (long)ci * longs + salt, varying, fixedValue); });
                        Parallel.For(0, chunks.Count, options, ci => { if (!ct.IsCancellationRequested) Interlocked.Add(ref errors, CheckAndInvert(chunks[ci], (long)ci * longs + salt, varying, fixedValue)); });
                        Parallel.For(0, chunks.Count, options, ci => { if (!ct.IsCancellationRequested) Interlocked.Add(ref errors, CheckInverted(chunks[ci], (long)ci * longs + salt, varying, fixedValue)); });
                    }
                    if (!ct.IsCancellationRequested) r.Rounds = round + 1;
                }
                r.Errors = errors;
                r.Seconds = clock.Elapsed.TotalSeconds;
                return r;
            }
            finally
            {
                chunks.Clear();
                GC.Collect(2, GCCollectionMode.Forced, true);
            }
        }

        static string Gb(long mb) { return (mb / 1024.0).ToString("0.0", CultureInfo.CurrentCulture) + " GB"; }

        const long Golden = unchecked((long)0x9E3779B97F4A7C15UL);

        static void Write(long[] a, long at, bool varying, long value)
        {
            if (varying) for (int k = 0; k < a.Length; k++) a[k] = unchecked((at + k) * Golden);
            else for (int k = 0; k < a.Length; k++) a[k] = value;
        }

        static long CheckAndInvert(long[] a, long at, bool varying, long value)
        {
            long wrong = 0;
            for (int k = 0; k < a.Length; k++)
            {
                long want = varying ? unchecked((at + k) * Golden) : value;
                if (a[k] != want) wrong++;
                a[k] = ~want;
            }
            return wrong;
        }

        /// <summary>From the end to the start: some faults only show in one direction.</summary>
        static long CheckInverted(long[] a, long at, bool varying, long value)
        {
            long wrong = 0;
            for (int k = a.Length - 1; k >= 0; k--) if (a[k] != ~(varying ? unchecked((at + k) * Golden) : value)) wrong++;
            return wrong;
        }

        public static DiagCheck MemoryVerdict(DiagCheck c, MemoryResult r, long totalMb)
        {
            if (r.TestedMb == 0 || r.Rounds == 0) return c.Set(CheckStatus.Skipped, "Too little free memory to test right now. Close some programs and try again.");
            c.Details.Add("Tested " + Gb(r.TestedMb) + (totalMb > 0 ? " of " + Gb(totalMb) + " (" + r.TestedMb * 100 / totalMb + "%)" : "") + " with 6 patterns and their opposites, " + Cmd.Plural(r.Rounds, "round", "rounds") + " in " + EventAnalyzer.Duration(TimeSpan.FromSeconds(r.Seconds)));
            if (r.Errors > 0)
            {
                c.Set(CheckStatus.Problem, r.Errors.ToString("N0", CultureInfo.CurrentCulture) + " values came back wrong. The memory is not reliable.");
                c.Advice.Add("Faulty memory causes crashes that look like graphics or driver problems.");
                return c;
            }
            c.Set(CheckStatus.Good, "No errors in the memory tested.");
            c.Advice.Add("Windows and open programs keep the rest of the memory. Only a test outside Windows reaches all of it: Windows Memory Diagnostic (at the top of this page) restarts the PC to do that.");
            return c;
        }

        // ------------------------------------------------------------------ what Windows noticed, and Windows itself

        /// <summary>Hardware errors, slowdowns and driver resets Windows logged while the tests ran. Null when there is nothing to report.</summary>
        public static DiagCheck Noticed(List<LogEvent> events, DateTime started)
        {
            var during = events.Where(e => e.Time >= started).ToList();
            var hardware = during.Where(e => e.Provider.IndexOf("WHEA-Logger", StringComparison.OrdinalIgnoreCase) >= 0 && e.Level >= 1 && e.Level <= 3).ToList();
            int resets = during.Count(e => e.Is("Display", 4101) || e.Is("nvlddmkm") && e.IsError);
            bool slowed = during.Any(e => e.Is("Microsoft-Windows-Kernel-Processor-Power", 37));
            if (hardware.Count == 0 && resets == 0 && !slowed) return null;
            var c = new DiagCheck(Diagnostics.Stability, "Logged during the tests") { Id = "tests.noticed" };
            var parts = new List<string>();
            if (hardware.Count > 0) parts.Add(Cmd.Plural(hardware.Count, "hardware error", "hardware errors"));
            if (resets > 0) parts.Add(Cmd.Plural(resets, "graphics driver error", "graphics driver errors"));
            if (slowed) parts.Add("the PC's firmware holding the processor back");
            c.Kind = hardware.Count > 0 ? "hardware" : resets > 0 ? "graphics" : "slowed";
            c.Set(hardware.Count + resets > 0 ? CheckStatus.Problem : CheckStatus.Info, "While the tests ran, Windows logged " + string.Join(", ", parts) + ".");
            foreach (var e in hardware.GroupBy(e => EventKnowledge.Explain(e).Title).Take(4)) c.Details.Add(e.Key + (e.Count() > 1 ? " x" + e.Count() : ""));
            if (hardware.Count > 0) c.Advice.Add("The hardware corrected or reported these itself, so a test can pass and still leave them. They are an early sign of an unstable overclock, undervolt or memory profile, or of a failing part.");
            return c;
        }

        /// <summary>Programs that crashed or stopped answering in the logs, the most frequent first.</summary>
        public static DiagCheck AppCrashes(List<LogEvent> events, int days)
        {
            var c = new DiagCheck(Diagnostics.Software, "Programs that crash") { Id = "log.apps", FromLogs = true };
            var list = events.Where(e => e.Is("Application Error", 1000) || e.Is("Application Hang", 1002)).ToList();
            if (list.Count == 0) return c.Set(CheckStatus.Good, "None in the last " + days + " days.");
            c.LastSeen = list.Max(e => e.Time);
            var apps = list.GroupBy(e => AppName(e.Message), StringComparer.OrdinalIgnoreCase).OrderByDescending(g => g.Count()).ToList();
            bool often = apps[0].Count() >= 5;
            c.Set(often ? CheckStatus.Warning : CheckStatus.Info, often ? apps[0].Key + " crashed or stopped answering " + apps[0].Count() + " times in the last " + days + " days."
                : Cmd.Plural(apps.Count, "program", "programs") + " crashed or stopped answering in the last " + days + " days.");
            foreach (var a in apps.Take(5)) c.Details.Add(a.Key + ": " + (a.Count() == 1 ? "once" : a.Count() + " times") + ", last at " + EventAnalyzer.When(a.Max(e => e.Time), null, DateTime.Now));
            return c;
        }

        static string AppName(string message)
        {
            var m = System.Text.RegularExpressions.Regex.Match(message ?? "", @"([^\s:,\\""]+\.exe)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            return m.Success ? m.Groups[1].Value : "A program";
        }

        /// <summary>Asks DISM whether Windows' own files are marked as damaged (a quick read; needs administrator rights).</summary>
        public static DiagCheck WindowsFiles(ISystem sys)
        {
            var c = new DiagCheck(Diagnostics.Software, "Windows' own files") { Id = "windows.files" };
            if (!sys.IsElevated) return c.Set(CheckStatus.Skipped, "Needs administrator rights. Run Tweak Bench as administrator to include it.");
            var r = sys.Run(ProcessRunner.System32("dism.exe"), "/English /Online /Cleanup-Image /CheckHealth", 180000);
            return FilesVerdict(c, r == null ? "" : r.Output ?? "");
        }

        public static DiagCheck FilesVerdict(DiagCheck c, string output)
        {
            if (output.IndexOf("No component store corruption detected", StringComparison.OrdinalIgnoreCase) >= 0) return c.Set(CheckStatus.Good, "Windows has no damaged files on record.");
            if (output.IndexOf("repairable", StringComparison.OrdinalIgnoreCase) >= 0) return c.Set(CheckStatus.Warning, "Windows has damaged files that can be repaired.");
            return c.Set(CheckStatus.Skipped, "Windows did not give an answer.");
        }
    }
}
