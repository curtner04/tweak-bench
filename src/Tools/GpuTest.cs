using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using TweakBench.Core;

namespace TweakBench.Tools
{
    /// <summary>A graphics card as DirectX lists it.</summary>
    public sealed class GpuAdapter
    {
        public int Index;
        public string Name = "";
        public long DedicatedMb;
        /// <summary>Vendor, device and board numbers: the same for a card listed twice, and for two identical cards.</summary>
        public string Model = "";
    }

    /// <summary>What one card did in the graphics test. Written as JSON by the test process and judged by the app.</summary>
    public sealed class GpuTestResult
    {
        public string Name = "";
        public double MathSeconds, MemorySeconds, FrameSeconds;
        /// <summary>Calculations compared with the first round, and with the processor's own answer.</summary>
        public long MathChecked, MathErrors, ProcessorMismatches;
        /// <summary>Billions of simple calculations a second: the whole phase, its first seconds and its last.</summary>
        public double MathRate, MathFirst, MathLast;
        public long MemoryMb, MemoryRounds, MemoryErrors;
        public double MemoryGbPerSecond;
        public long Frames, FramesChecked, WrongPixels;
        public double Fps, FpsFirst, FpsLast;
        /// <summary>The card stopped answering or the driver reset: what DirectX said. "" when it finished.</summary>
        public string Lost = "";
        /// <summary>The test could not run on this card (not a fault). "" when it ran.</summary>
        public string Skipped = "";
    }

    /// <summary>
    /// The graphics card test: checked calculations at full load, a write-and-read-back test of the free video memory, and a fixed 3D scene
    /// drawn off screen whose pixels must be the same every time. Uses DirectX 11, which every Windows 10/11 PC has, so it works on NVIDIA,
    /// AMD and Intel. It runs in a second Tweak Bench process (<see cref="Argument"/>): when a failing card takes the driver down, the app stays.
    /// Work goes to the card in slices far below Windows' 2-second limit, so a slow card is not mistaken for a hung one.
    /// </summary>
    public static class GpuTest
    {
        public const string Argument = "--gpu-test";

        // ------------------------------------------------------------------ the parent's side

        /// <summary>Runs the test on one card in its own process. <paramref name="progress"/> gets a description (any thread).</summary>
        public static GpuTestResult RunChild(string exe, GpuAdapter card, int seconds, CancellationToken ct, Action<string> progress)
        {
            GpuTestResult result = null;
            var last = Stopwatch.StartNew();
            var psi = new ProcessStartInfo(exe, Argument + " " + card.Index.ToString(CultureInfo.InvariantCulture) + " " + seconds.ToString(CultureInfo.InvariantCulture))
            { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, StandardOutputEncoding = Encoding.UTF8 };
            using (var p = new Process { StartInfo = psi })
            {
                p.OutputDataReceived += (s, e) =>
                {
                    if (e.Data == null) return;
                    last.Restart();
                    if (e.Data.StartsWith("P ", StringComparison.Ordinal)) progress(e.Data.Substring(2));
                    else if (e.Data.StartsWith("R ", StringComparison.Ordinal)) try { result = Json.Deserialize<GpuTestResult>(e.Data.Substring(2)); } catch (Exception) { }
                };
                p.Start();
                p.BeginOutputReadLine();
                bool silent = false;
                while (!p.WaitForExit(200))
                {
                    if (!ct.IsCancellationRequested && !(silent = last.Elapsed.TotalSeconds > 60)) continue;
                    try { p.Kill(); } catch (Exception) { }
                    p.WaitForExit(10000);
                    if (silent) return new GpuTestResult { Name = card.Name, Lost = "The card gave no answer for 60 seconds." };
                    return null;
                }
                p.WaitForExit();    // the output has been read to its end
                return result ?? new GpuTestResult { Name = card.Name, Lost = "The test stopped unexpectedly (code 0x" + p.ExitCode.ToString("X8", CultureInfo.InvariantCulture) + "), usually because the graphics driver crashed." };
            }
        }

        static string N(double v, string f = "N0") { return v.ToString(f, CultureInfo.CurrentCulture); }

        /// <summary>Judges one card's result. <paramref name="samples"/> are NVIDIA sensor readings from the test, or empty; <paramref name="before"/> is this card's last score.</summary>
        public static List<DiagCheck> Verdict(GpuTestResult r, List<GpuSample> samples, GpuScore before)
        {
            var list = new List<DiagCheck>();
            var c = new DiagCheck(Diagnostics.Graphics, r.Name + " stress test") { Id = "gpu.load" };
            list.Add(c);
            if (r.Skipped.Length > 0) { c.Set(CheckStatus.Skipped, r.Skipped); return list; }
            if (r.MathChecked > 0) c.Details.Add("Calculations: " + N(r.MathChecked / 1e6) + " million results compared, " + N(r.MathErrors + r.ProcessorMismatches) + " wrong");
            if (r.MemoryRounds > 0) c.Details.Add("Video memory: " + N(r.MemoryMb / 1024.0, "0.0") + " GB written and read back " + r.MemoryRounds + " times, " + N(r.MemoryErrors) + " wrong values");
            if (r.Frames > 0) c.Details.Add("3D scene: " + N(r.Frames) + " frames drawn, " + N(r.FramesChecked) + " compared pixel by pixel, " + N(r.WrongPixels) + " wrong pixels");
            long wrong = r.MathErrors + r.ProcessorMismatches + r.MemoryErrors + r.WrongPixels;
            var hot = Diagnostics.Worst(samples);
            var busy = samples.Where(s => s.Util >= 50).Select(s => s.TempC).Where(v => !double.IsNaN(v)).ToList();
            if (busy.Count > 0) c.Details.Add("Hottest while busy: " + N(busy.Max(), "0") + " °C" + (double.IsNaN(hot.PowerW) ? "" : ", up to " + N(hot.PowerW, "0") + " W"));
            bool faded = Faded(r.MathFirst, r.MathLast) || Faded(r.FpsFirst, r.FpsLast);
            if (r.Lost.Length > 0)
            {
                c.Kind = "lost";
                c.Set(CheckStatus.Problem, "The card stopped working during the test. " + r.Lost);
            }
            else if (wrong > 0)
            {
                c.Kind = r.MemoryErrors > 0 && r.MathErrors + r.ProcessorMismatches + r.WrongPixels == 0 ? "memory" : "errors";
                c.Set(CheckStatus.Problem, c.Kind == "memory" ? "The card's own memory gave back wrong values." : "The card gave wrong answers under load. In games that shows as flicker, odd colours or crashes.");
            }
            else if (hot != null && (hot.HwSlowdown || hot.HwPowerBrake || hot.TempC >= 90))
            {
                c.Kind = "hot";
                c.Set(CheckStatus.Warning, "Every result was correct, but the card " + (hot.TempC >= 90 ? "got very hot (" + N(hot.TempC, "0") + " °C)." : "slowed itself down to protect against heat or bad power."));
            }
            else if (faded)
            {
                c.Kind = "slow";
                c.Set(CheckStatus.Warning, "Every result was correct, but the card slowed down a lot during the test.");
            }
            else c.Set(CheckStatus.Good, "Every calculation, memory value and picture was correct under full load.");
            if (r.MathFirst > 0 && faded) c.Details.Add("Speed at the start and the end: " + N(r.MathFirst) + " and " + N(r.MathLast) + " billion calculations a second, " + N(r.FpsFirst) + " and " + N(r.FpsLast) + " frames a second");
            if (r.Lost.Length == 0 && r.Fps > 0) list.Add(Benchmark(r, before));
            return list;
        }

        /// <summary>More than a quarter slower at the end than at the start.</summary>
        static bool Faded(double first, double last) { return first > 0 && last > 0 && last < first * 0.75; }

        static DiagCheck Benchmark(GpuTestResult r, GpuScore before)
        {
            var b = new DiagCheck(Diagnostics.Graphics, r.Name + " benchmark") { Id = "gpu.benchmark" };
            b.Metric = N(r.Fps) + " frames a second";
            b.Set(CheckStatus.Info, N(r.Fps) + " frames a second in the 3D scene, " + N(r.MathRate) + " billion calculations a second, video memory " + N(r.MemoryGbPerSecond) + " GB a second.");
            b.Details.Add("These are Tweak Bench's own numbers. Compare them with this PC's earlier runs, not with other benchmarks.");
            if (before == null || before.Fps <= 0) return b;
            double change = r.Fps / before.Fps - 1;
            b.Details.Add("Last time (" + before.When() + "): " + N(before.Fps) + " frames a second, " + N(before.Math) + " billion calculations, " + N(before.Memory) + " GB a second");
            if (change < -0.2)
            {
                b.Kind = "slower";
                b.Set(CheckStatus.Warning, "The 3D scene ran " + N(-change * 100, "0") + "% slower than last time: " + N(r.Fps) + " frames a second instead of " + N(before.Fps) + ".");
            }
            return b;
        }

        // ------------------------------------------------------------------ the test process

        /// <summary>--gpu-test INDEX SECONDS: tests one card and writes "P text" progress lines and one "R json" result line.</summary>
        public static int RunProcess(string[] args, Action<string> write)
        {
            int index, seconds;
            if (args.Length < 3 || !int.TryParse(args[1], out index) || !int.TryParse(args[2], out seconds)) return 1;
            seconds = Math.Max(6, Math.Min(4 * 3600, seconds));
            var r = new GpuTestResult();
            try
            {
                using (var d = new Device(index))
                {
                    r.Name = d.Name;
                    try { d.Run(r, seconds, s => write("P " + s)); }
                    catch (LostException ex) { r.Lost = ex.Message; }
                }
            }
            catch (UnsupportedException ex) { r.Skipped = ex.Message; }
            write("R " + Json.Serialize(r));
            return 0;
        }

        sealed class LostException : Exception { public LostException(string m) : base(m) { } }
        sealed class UnsupportedException : Exception { public UnsupportedException(string m) : base(m) { } }

        /// <summary>The cards DirectX lists, without Windows' software renderer.</summary>
        public static List<GpuAdapter> Adapters()
        {
            var list = new List<GpuAdapter>();
            IntPtr factory;
            Guid id = FactoryId;
            if (CreateDXGIFactory1(ref id, out factory) != 0) return list;
            try
            {
                for (int i = 0; i < 16; i++)
                {
                    IntPtr a;
                    if (Fn<GetChild>(factory, 12)(factory, (uint)i, out a) != 0) break;
                    try
                    {
                        AdapterDesc d;
                        if (Fn<GetAdapterDesc>(a, 10)(a, out d) != 0 || (d.Flags & 2) != 0) continue;
                        list.Add(new GpuAdapter { Index = i, Name = (d.Description ?? "").Trim(), DedicatedMb = (long)((ulong)d.DedicatedVideoMemory >> 20), Model = d.Vendor + "/" + d.Device + "/" + d.SubSys + "/" + d.Revision });
                    }
                    finally { Marshal.Release(a); }
                }
            }
            finally { Marshal.Release(factory); }
            return list;
        }

        /// <summary>
        /// DirectX can list one card twice (a Remote Desktop session does), and nothing in the listing tells that from two identical cards.
        /// <paramref name="installed"/> are the card names Windows' device list has, one per real card: no more entries than that are kept.
        /// </summary>
        public static List<GpuAdapter> Distinct(List<GpuAdapter> listed, List<string> installed)
        {
            var keep = new List<GpuAdapter>();
            foreach (var a in listed)
            {
                int real = installed.Count(n => string.Equals((n ?? "").Trim(), a.Name, StringComparison.OrdinalIgnoreCase));
                if (real == 0 || keep.Count(k => k.Model == a.Model && k.Name == a.Name) < real) keep.Add(a);
            }
            return keep;
        }

        /// <summary>The same integer mixing as the shader, on the processor: the known-good answer.</summary>
        public static uint Mix(uint x, int rounds)
        {
            unchecked { for (int i = 0; i < rounds; i++) { x ^= x << 13; x ^= x >> 17; x ^= x << 5; x = x * 1664525u + 1013904223u; } }
            return x;
        }

        const string MathShader = @"
RWStructuredBuffer<uint> Data : register(u0);
RWStructuredBuffer<uint> Wrong : register(u1);
cbuffer C : register(b0) { uint Seed; uint Rounds; uint Check; uint Float; }
[numthreads(256, 1, 1)]
void main(uint3 id : SV_DispatchThreadID)
{
    uint x = id.x ^ Seed;
    float4 f = float4(id.x & 1023, 1, 2, 3) * 0.001;
    [loop] for (uint i = 0; i < Rounds; i++)
    {
        x ^= x << 13; x ^= x >> 17; x ^= x << 5; x = x * 1664525u + 1013904223u;
        if (Float) { f = f * 0.9999 + f.yzwx * 0.0001; f = f * 1.0001 + 0.00001; }
    }
    if (Float) x ^= asuint(f.x) ^ asuint(f.y) ^ asuint(f.z) ^ asuint(f.w);
    if (Check) { if (Data[id.x] != x) InterlockedAdd(Wrong[0], 1); }
    else Data[id.x] = x;
}";

        const string MemoryShader = @"
RWStructuredBuffer<uint> Data : register(u0);
RWStructuredBuffer<uint> Wrong : register(u1);
cbuffer C : register(b0) { uint Seed; uint Pattern; uint Check; uint Unused; }
[numthreads(256, 1, 1)]
void main(uint3 id : SV_DispatchThreadID)
{
    uint i = id.y * 262144 + id.x;
    uint v = (i + Seed) * 2654435769u;
    uint p = Pattern % 6;
    if (p == 0) v = 0x55555555; else if (p == 1) v = 0xAAAAAAAA; else if (p == 2) v = 0; else if (p == 3) v = 0xFFFFFFFF; else if (p == 4) v = ~v;
    if (Check) { if (Data[i] != v) InterlockedAdd(Wrong[0], 1); }
    else Data[i] = v;
}";

        const string SceneShader = @"
struct V { float4 pos : SV_Position; float2 uv : TEXCOORD0; };
V vs(uint id : SV_VertexID)
{
    V o; float2 t = float2((id << 1) & 2, id & 2);
    o.uv = t; o.pos = float4(t * float2(2, -2) + float2(-1, 1), 0, 1); return o;
}
float Far(float3 p) { float3 q = frac(p) - 0.5; return min(length(q) - 0.22, length(max(abs(q) - 0.09, 0)) ); }
float4 ps(V i) : SV_Target
{
    float3 dir = normalize(float3(i.uv * 2 - 1, 1.2)), p = float3(0.5, 0.5, 0), light = 0;
    float t = 0; int n = 0;
    [loop] for (; n < 96; n++) { float d = Far(p + dir * t); if (d < 0.0005) break; t += d * 0.7; }
    float3 h = p + dir * t; float2 e = float2(0.001, 0);
    float3 nrm = normalize(float3(Far(h + e.xyy) - Far(h - e.xyy), Far(h + e.yxy) - Far(h - e.yxy), Far(h + e.yyx) - Far(h - e.yyx)) + 1e-6);
    [loop] for (int k = 0; k < 24; k++) { float a = k * 0.2618; light += saturate(dot(nrm, float3(cos(a), sin(a), -0.6))) * (0.5 + 0.5 * cos(a + float3(0, 2, 4))); }
    return float4(light / 12 * exp(-t * 0.15), 1);
}";

        const string PixelShader = @"
Texture2D<float4> Picture : register(t0);
RWStructuredBuffer<uint> Data : register(u0);
RWStructuredBuffer<uint> Wrong : register(u1);
cbuffer C : register(b0) { uint Width; uint Unused1; uint Check; uint Unused2; }
[numthreads(16, 16, 1)]
void main(uint3 id : SV_DispatchThreadID)
{
    uint4 c = (uint4)(Picture[id.xy] * 255 + 0.5);
    uint v = c.x | c.y << 8 | c.z << 16 | c.w << 24;
    uint i = id.y * Width + id.x;
    if (Check) { if (Data[i] != v) InterlockedAdd(Wrong[0], 1); }
    else Data[i] = v;
}";

        /// <summary>One card's DirectX 11 device with the few calls the test needs, made straight through the COM function tables.</summary>
        sealed class Device : IDisposable
        {
            const int MathCount = 1 << 20, W = 2560, H = 1440, InFlight = 3;
            const long ChunkMb = 256;

            public readonly string Name = "";
            IntPtr adapter, device, ctx;
            readonly List<IntPtr> owned = new List<IntPtr>();
            readonly Queue<IntPtr> waiting = new Queue<IntPtr>();
            readonly Stack<IntPtr> free = new Stack<IntPtr>();
            IntPtr constants, wrong, wrongView, wrongRead;

            SetShader csShader; SetViews csUavs2; SetList csConstants, csTextures; DispatchFn dispatch; UpdateFn update; VoidOne end; GetDataFn getData; VoidNone flush;

            public Device(int index)
            {
                IntPtr factory;
                Guid id = FactoryId;
                if (CreateDXGIFactory1(ref id, out factory) != 0) throw new UnsupportedException("DirectX did not start.");
                try { if (Fn<GetChild>(factory, 12)(factory, (uint)index, out adapter) != 0) throw new UnsupportedException("The card was not found."); }
                finally { Marshal.Release(factory); }
                AdapterDesc d;
                Fn<GetAdapterDesc>(adapter, 10)(adapter, out d);
                Name = (d.Description ?? "").Trim();
                int level;
                var levels = new[] { 0xb000 };
                int hr = D3D11CreateDevice(adapter, 0, IntPtr.Zero, 0, levels, 1, 7, out device, out level, out ctx);
                if (hr != 0) throw new UnsupportedException("This card has no DirectX 11 support (0x" + hr.ToString("X8", CultureInfo.InvariantCulture) + ").");
                csShader = Fn<SetShader>(ctx, 69); csUavs2 = Fn<SetViews>(ctx, 68); csConstants = Fn<SetList>(ctx, 71); csTextures = Fn<SetList>(ctx, 67);
                dispatch = Fn<DispatchFn>(ctx, 41); update = Fn<UpdateFn>(ctx, 48); end = Fn<VoidOne>(ctx, 28); getData = Fn<GetDataFn>(ctx, 29); flush = Fn<VoidNone>(ctx, 111);
                for (int i = 0; i < InFlight; i++) { var q = new QueryDesc(); IntPtr p; Must(Fn<CreateQueryFn>(device, 24)(device, ref q, out p)); free.Push(Own(p)); }
                constants = Buffer(16, 4, 0, 0, 0);
                wrong = Buffer(16, 0x80, 0, 0x40, 4);
                wrongView = Uav(wrong);
                wrongRead = Buffer(16, 0, 0x20000, 0, 0, 3);
                csConstants(ctx, 0, 1, new[] { constants });
            }

            IntPtr Own(IntPtr p) { owned.Add(p); return p; }

            void Must(int hr)
            {
                if (hr >= 0) return;
                int reason = Fn<Hr>(device, 39)(device);
                if (reason < 0) throw new LostException(Reason(reason));
                if (hr == unchecked((int)0x8007000E)) throw new UnsupportedException("There was not enough free video memory for the test. Close games and try again.");
                throw new LostException("DirectX reported error 0x" + hr.ToString("X8", CultureInfo.InvariantCulture) + ".");
            }

            static string Reason(int hr)
            {
                switch (unchecked((uint)hr))
                {
                    case 0x887A0006: return "It hung and Windows reset it.";
                    case 0x887A0005: return "Windows lost contact with it.";
                    case 0x887A0007: return "Its driver was reset.";
                    case 0x887A0020: return "Its driver had an internal error.";
                    default: return "DirectX reported error 0x" + hr.ToString("X8", CultureInfo.InvariantCulture) + ".";
                }
            }

            IntPtr Buffer(uint bytes, uint bind, uint cpu, uint misc, uint stride, uint usage = 0)
            {
                var d = new BufferDesc { ByteWidth = bytes, Usage = usage, BindFlags = bind, Cpu = cpu, Misc = misc, Stride = stride };
                IntPtr p;
                Must(Fn<CreateBufferFn>(device, 3)(device, ref d, IntPtr.Zero, out p));
                return Own(p);
            }

            IntPtr View(int slot, IntPtr resource) { IntPtr v; Must(Fn<CreateViewFn>(device, slot)(device, resource, IntPtr.Zero, out v)); return Own(v); }
            IntPtr Uav(IntPtr resource) { return View(8, resource); }

            void Drop(IntPtr p) { if (owned.Remove(p)) Marshal.Release(p); }

            IntPtr Shader(string source, string entry, string profile, int slot)
            {
                byte[] text = Encoding.ASCII.GetBytes(source);
                IntPtr code, errors;
                int hr = D3DCompile(text, (IntPtr)text.Length, null, IntPtr.Zero, IntPtr.Zero, entry, profile, 1 << 15, 0, out code, out errors);
                string message = errors == IntPtr.Zero ? "" : Marshal.PtrToStringAnsi(Fn<BlobPointer>(errors, 3)(errors));
                if (errors != IntPtr.Zero) Marshal.Release(errors);
                if (hr != 0) throw new UnsupportedException("A test program could not be built: " + message);
                try
                {
                    IntPtr s;
                    Must(Fn<CreateShaderFn>(device, slot)(device, Fn<BlobPointer>(code, 3)(code), Fn<BlobPointer>(code, 4)(code), IntPtr.Zero, out s));
                    return Own(s);
                }
                finally { Marshal.Release(code); }
            }

            void Constants(uint a, uint b, uint c, uint d)
            {
                var h = GCHandle.Alloc(new[] { a, b, c, d }, GCHandleType.Pinned);
                try { update(ctx, constants, 0, IntPtr.Zero, h.AddrOfPinnedObject(), 0, 0); } finally { h.Free(); }
            }

            // ---- pacing: at most a few slices are queued, and each is waited for

            /// <summary>Ends a slice of work; waits when too many are queued.</summary>
            void Submit()
            {
                if (free.Count == 0) WaitOne();
                IntPtr q = free.Pop();
                end(ctx, q);
                flush(ctx);
                waiting.Enqueue(q);
            }

            void WaitOne()
            {
                IntPtr q = waiting.Dequeue();
                var clock = Stopwatch.StartNew();
                int done, hr;
                while ((hr = getData(ctx, q, out done, 4, 0)) == 1)
                {
                    if (clock.ElapsedMilliseconds > 2) Thread.Sleep(1); else Thread.Yield();
                    if (clock.ElapsedMilliseconds > 30000) throw new LostException("It did not finish its work within 30 seconds.");
                }
                free.Push(q);
                Must(hr);
            }

            void WaitAll() { while (waiting.Count > 0) WaitOne(); }

            void ClearWrong() { Fn<ClearUavFn>(ctx, 51)(ctx, wrongView, new uint[4]); }

            long ReadWrong()
            {
                WaitAll();
                var v = Read(wrongRead, wrong, 1);
                return v[0];
            }

            uint[] Read(IntPtr staging, IntPtr source, int count)
            {
                Fn<CopyFn>(ctx, 47)(ctx, staging, source);
                Mapped m;
                Must(Fn<MapFn>(ctx, 14)(ctx, staging, 0, 1, 0, out m));
                var ints = new int[count];
                Marshal.Copy(m.Data, ints, 0, count);
                Fn<UnmapFn>(ctx, 15)(ctx, staging, 0);
                return ints.Select(i => unchecked((uint)i)).ToArray();
            }

            // ---- the phases

            public void Run(GpuTestResult r, int seconds, Action<string> say)
            {
                MathPhase(r, seconds * 0.45, say);
                MemoryPhase(r, seconds * 0.25, say);
                ScenePhase(r, seconds * 0.30, say);
            }

            static string Left(string what, double done, double total) { return what + " (" + Math.Min((int)done, (int)total) + " of " + (int)total + " s)"; }

            /// <summary>Rates from the first and last seconds of a phase, to see it slow down.</summary>
            sealed class Rates
            {
                readonly List<KeyValuePair<double, double>> points = new List<KeyValuePair<double, double>>();
                public void Add(double at, double amount) { points.Add(new KeyValuePair<double, double>(at, amount)); }
                public double Between(double from, double to)
                {
                    var a = points.Where(p => p.Key >= from && p.Key <= to).ToList();
                    return a.Count < 2 || a.Last().Key - a[0].Key < 0.2 ? 0 : (a.Last().Value - a[0].Value) / (a.Last().Key - a[0].Key);
                }
                public double End { get { return points.Count == 0 ? 0 : points.Last().Key; } }
            }

            void MathPhase(GpuTestResult r, double seconds, Action<string> say)
            {
                const string what = "Checking the card's calculations at full load";
                say(what);
                IntPtr shader = Shader(MathShader, "main", "cs_5_0", 18);
                IntPtr data = Buffer(MathCount * 4, 0x80, 0, 0x40, 4), view = Uav(data);
                IntPtr read = Buffer(MathCount * 4, 0, 0x20000, 0, 0, 3);
                csShader(ctx, shader, IntPtr.Zero, 0);
                csUavs2(ctx, 0, 2, new[] { view, wrongView }, IntPtr.Zero);
                ClearWrong();

                // The integer part has one right answer, which the processor works out too.
                const uint seed = 0x1234567;
                Constants(seed, 500, 0, 0);
                dispatch(ctx, MathCount / 256, 1, 1);
                Submit(); WaitAll();
                var got = Read(read, data, MathCount);
                for (int i = 0; i < MathCount; i += 64) if (got[i] != Mix((uint)i ^ seed, 500)) r.ProcessorMismatches++;

                // Find a slice of about 40 ms.
                uint rounds = 500;
                for (int i = 0; i < 12; i++)
                {
                    Constants(seed, rounds, 0, 1);
                    var t = Stopwatch.StartNew();
                    dispatch(ctx, MathCount / 256, 1, 1);
                    Submit(); WaitAll();
                    double ms = Math.Max(0.5, t.Elapsed.TotalMilliseconds);
                    if (ms > 25 && ms < 80) break;
                    rounds = (uint)Math.Max(50, Math.Min(2000000, rounds * Math.Max(0.1, Math.Min(4, 40 / ms))));
                }
                Constants(seed, rounds, 0, 1);
                dispatch(ctx, MathCount / 256, 1, 1);
                Submit(); WaitAll();
                Constants(seed, rounds, 1, 1);

                var clock = Stopwatch.StartNew();
                double told = 0;
                long slices = 0;
                var rates = new Rates();
                // 8 integer and 16 floating point steps a round for each value.
                double each = MathCount * (double)rounds * 24 / 1e9;
                while (clock.Elapsed.TotalSeconds < seconds)
                {
                    dispatch(ctx, MathCount / 256, 1, 1);
                    Submit();
                    slices++;
                    double now = clock.Elapsed.TotalSeconds;
                    if (slices > InFlight) rates.Add(now, slices * each);
                    if (now - told >= 1) { told = now; say(Left(what, now, seconds)); }
                }
                r.MathErrors = ReadWrong();
                r.MathSeconds = clock.Elapsed.TotalSeconds;
                r.MathChecked = slices * MathCount;
                r.MathRate = slices * each / r.MathSeconds;
                r.MathFirst = rates.Between(0, 3);
                r.MathLast = rates.Between(rates.End - 3, rates.End);
                csUavs2(ctx, 0, 2, new IntPtr[2], IntPtr.Zero);
                Drop(view); Drop(data); Drop(read);
            }

            /// <summary>How much video memory may be filled: what Windows still allows this program, minus room for the desktop, at most 90% of the card.</summary>
            long FreeMb()
            {
                AdapterDesc d;
                Fn<GetAdapterDesc>(adapter, 10)(adapter, out d);
                long dedicated = (long)((ulong)d.DedicatedVideoMemory >> 20);
                bool shared = dedicated < 1024;    // built-in graphics use the PC's memory: a sample is enough, the memory test covers the rest
                IntPtr a3;
                Guid id = Adapter3Id;
                long mb = shared ? 512 : dedicated / 2;
                if (Marshal.QueryInterface(adapter, ref id, out a3) == 0)
                {
                    try { MemoryInfo m; if (Fn<MemoryInfoFn>(a3, 14)(a3, 0, 0, out m) == 0) mb = ((long)m.Budget - (long)m.Usage) / 1048576 - 768; }
                    finally { Marshal.Release(a3); }
                }
                return shared ? Math.Min(mb, 1024) : Math.Min(mb, dedicated * 9 / 10);
            }

            void MemoryPhase(GpuTestResult r, double seconds, Action<string> say)
            {
                const string what = "Writing and reading back video memory";
                say(what);
                IntPtr shader = Shader(MemoryShader, "main", "cs_5_0", 18);
                var chunks = new List<KeyValuePair<IntPtr, IntPtr>>();
                long target = FreeMb();
                for (long mb = 0; mb + ChunkMb <= target; mb += ChunkMb)
                {
                    // The card may refuse before the budget is used up; test what it gave.
                    var d = new BufferDesc { ByteWidth = (uint)(ChunkMb * 1048576), BindFlags = 0x80, Misc = 0x40, Stride = 4 };
                    IntPtr p, v;
                    if (Fn<CreateBufferFn>(device, 3)(device, ref d, IntPtr.Zero, out p) < 0) break;
                    Own(p);
                    if (Fn<CreateViewFn>(device, 8)(device, p, IntPtr.Zero, out v) < 0) { Drop(p); break; }
                    chunks.Add(new KeyValuePair<IntPtr, IntPtr>(p, Own(v)));
                }
                if (chunks.Count == 0) return;
                csShader(ctx, shader, IntPtr.Zero, 0);
                csUavs2(ctx, 1, 1, new[] { wrongView }, IntPtr.Zero);
                ClearWrong();
                var clock = Stopwatch.StartNew();
                double told = 0, moved = 0;
                uint round = 0;
                // Every pattern is written to all of it before any is read back, so values have to survive in the card's memory chips.
                while (round < 2 || clock.Elapsed.TotalSeconds < seconds)
                {
                    foreach (uint check in new uint[] { 0, 1 })
                        for (int i = 0; i < chunks.Count; i++)
                        {
                            Constants((uint)i * 7919 + round, 5 - round % 6, check, 0);
                            csUavs2(ctx, 0, 1, new[] { chunks[i].Value }, IntPtr.Zero);
                            dispatch(ctx, 1024, 256, 1);
                            Submit();
                            moved += ChunkMb / 1024.0;
                            double now = clock.Elapsed.TotalSeconds;
                            if (now - told >= 1) { told = now; say(Left(what + ", " + (chunks.Count * ChunkMb / 1024.0).ToString("0.0", CultureInfo.CurrentCulture) + " GB", now, seconds)); }
                        }
                    round++;
                }
                r.MemoryErrors = ReadWrong();
                r.MemorySeconds = clock.Elapsed.TotalSeconds;
                r.MemoryGbPerSecond = moved / r.MemorySeconds;
                r.MemoryMb = chunks.Count * ChunkMb;
                r.MemoryRounds = round;
                csUavs2(ctx, 0, 2, new IntPtr[2], IntPtr.Zero);
                foreach (var c in chunks) { Drop(c.Value); Drop(c.Key); }
                flush(ctx);
            }

            void ScenePhase(GpuTestResult r, double seconds, Action<string> say)
            {
                const string what = "Drawing a 3D scene and comparing every picture";
                say(what);
                IntPtr vs = Shader(SceneShader, "vs", "vs_5_0", 12), ps = Shader(SceneShader, "ps", "ps_5_0", 15), cs = Shader(PixelShader, "main", "cs_5_0", 18);
                var td = new TextureDesc { Width = W, Height = H, Mips = 1, Array = 1, Format = 28, Samples = 1, BindFlags = 0x20 | 0x8 };
                IntPtr tex;
                Must(Fn<CreateTextureFn>(device, 5)(device, ref td, IntPtr.Zero, out tex));
                Own(tex);
                IntPtr target = View(9, tex), picture = View(7, tex);
                IntPtr data = Buffer(W * H * 4, 0x80, 0, 0x40, 4), view = Uav(data);
                var setTargets = Fn<SetTargetsFn>(ctx, 33);
                var draw = Fn<DrawFn>(ctx, 13);
                Fn<SetShader>(ctx, 11)(ctx, vs, IntPtr.Zero, 0);
                Fn<SetShader>(ctx, 9)(ctx, ps, IntPtr.Zero, 0);
                Fn<TopologyFn>(ctx, 24)(ctx, 4);
                var port = new Viewport { W = W, H = H, MaxDepth = 1 };
                Fn<ViewportFn>(ctx, 44)(ctx, 1, ref port);
                csShader(ctx, cs, IntPtr.Zero, 0);
                csUavs2(ctx, 0, 2, new[] { view, wrongView }, IntPtr.Zero);
                ClearWrong();
                var one = new[] { target };
                Action<int> frames = n =>
                {
                    setTargets(ctx, 1, one, IntPtr.Zero);
                    for (int i = 0; i < n; i++) draw(ctx, 3, 0);
                    setTargets(ctx, 0, null, IntPtr.Zero);
                };
                Action<uint> compare = check =>
                {
                    Constants(W, 0, check, 0);
                    csTextures(ctx, 0, 1, new[] { picture });
                    dispatch(ctx, W / 16, H / 16, 1);
                    csTextures(ctx, 0, 1, new IntPtr[1]);
                };
                frames(1); Submit(); WaitAll();
                // A slice is as many frames as fit in about 25 ms.
                int batch = 1;
                for (int i = 0; i < 4; i++)
                {
                    var t = Stopwatch.StartNew();
                    frames(batch); Submit(); WaitAll();
                    double ms = Math.Max(0.1, t.Elapsed.TotalMilliseconds);
                    batch = (int)Math.Max(1, Math.Min(400, batch * Math.Min(8, 25 / ms)));
                }

                // Drivers swap in a faster version of a shader after the first frames, which can round a few pixels differently, so the picture
                // to compare with is taken after that. A swap that comes later is told from a fault below.
                var warm = Stopwatch.StartNew();
                while (warm.Elapsed.TotalSeconds < 1) { frames(batch); Submit(); }
                Action reference = () => { frames(1); compare(0); Submit(); WaitAll(); };
                Func<long> wrongNow = () => { ClearWrong(); frames(1); compare(1); Submit(); return ReadWrong(); };
                reference();

                var clock = Stopwatch.StartNew();
                double told = 0, looked = 0;
                long slices = 0;
                bool swapped = false;
                var rates = new Rates();
                Action look = () =>
                {
                    long bad = ReadWrong();
                    if (bad == 0) return;
                    // Still the same difference in two more frames: the driver draws it another way now. That may happen once; a fault comes and goes.
                    long a = wrongNow(), b = a == 0 ? 0 : wrongNow();
                    ClearWrong();
                    if (!swapped && a > 0 && a == b) { swapped = true; reference(); if (wrongNow() == 0) { ClearWrong(); return; } ClearWrong(); }
                    r.WrongPixels += bad;
                };
                while (clock.Elapsed.TotalSeconds < seconds)
                {
                    if (clock.Elapsed.TotalSeconds - looked >= 2) { look(); looked = clock.Elapsed.TotalSeconds; }
                    frames(batch);
                    compare(1);
                    Submit();
                    slices++;
                    double now = clock.Elapsed.TotalSeconds;
                    if (slices > InFlight) rates.Add(now, slices * batch);
                    if (now - told >= 1) { told = now; say(Left(what, now, seconds)); }
                }
                look();
                r.FrameSeconds = clock.Elapsed.TotalSeconds;
                r.Frames = slices * batch;
                r.FramesChecked = slices;
                r.Fps = r.Frames / r.FrameSeconds;
                r.FpsFirst = rates.Between(0, 3);
                r.FpsLast = rates.Between(rates.End - 3, rates.End);
            }

            public void Dispose()
            {
                for (int i = owned.Count - 1; i >= 0; i--) Marshal.Release(owned[i]);
                owned.Clear();
                if (ctx != IntPtr.Zero) Marshal.Release(ctx);
                if (device != IntPtr.Zero) Marshal.Release(device);
                if (adapter != IntPtr.Zero) Marshal.Release(adapter);
                ctx = device = adapter = IntPtr.Zero;
            }
        }

        // ------------------------------------------------------------------ DirectX declarations (slots from d3d11.h and dxgi1_4.h)

        static readonly Guid FactoryId = new Guid("770aae78-f26f-4dba-a829-253c83d1b387"), Adapter3Id = new Guid("645967a4-1392-4310-a798-8053ce3e93fd");

        static T Fn<T>(IntPtr o, int slot) where T : class
        {
            return (T)(object)Marshal.GetDelegateForFunctionPointer(Marshal.ReadIntPtr(Marshal.ReadIntPtr(o), slot * IntPtr.Size), typeof(T));
        }

        [DllImport("dxgi.dll")] static extern int CreateDXGIFactory1(ref Guid id, out IntPtr factory);
        [DllImport("d3d11.dll")] static extern int D3D11CreateDevice(IntPtr adapter, int driver, IntPtr software, uint flags, int[] levels, uint count, uint sdk, out IntPtr device, out int level, out IntPtr context);
        [DllImport("d3dcompiler_47.dll", CharSet = CharSet.Ansi)]
        static extern int D3DCompile(byte[] source, IntPtr size, string name, IntPtr defines, IntPtr include, string entry, string profile, uint flags, uint flags2, out IntPtr code, out IntPtr errors);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct AdapterDesc
        {
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Description;
            public uint Vendor, Device, SubSys, Revision;
            public UIntPtr DedicatedVideoMemory, DedicatedSystemMemory, SharedSystemMemory;
            public uint LuidLow; public int LuidHigh;
            public uint Flags;
        }
        [StructLayout(LayoutKind.Sequential)] struct BufferDesc { public uint ByteWidth, Usage, BindFlags, Cpu, Misc, Stride; }
        [StructLayout(LayoutKind.Sequential)] struct TextureDesc { public uint Width, Height, Mips, Array, Format, Samples, Quality, Usage, BindFlags, Cpu, Misc; }
        [StructLayout(LayoutKind.Sequential)] struct QueryDesc { public uint Query, Misc; }
        [StructLayout(LayoutKind.Sequential)] struct Mapped { public IntPtr Data; public uint Row, Depth; }
        [StructLayout(LayoutKind.Sequential)] struct Viewport { public float X, Y, W, H, MinDepth, MaxDepth; }
        [StructLayout(LayoutKind.Sequential)] struct MemoryInfo { public ulong Budget, Usage, Available, Reserved; }

        delegate int Hr(IntPtr t);
        delegate int GetChild(IntPtr t, uint index, out IntPtr child);
        delegate int GetAdapterDesc(IntPtr t, out AdapterDesc d);
        delegate int MemoryInfoFn(IntPtr t, uint node, int segment, out MemoryInfo info);
        delegate IntPtr BlobPointer(IntPtr t);
        delegate int CreateBufferFn(IntPtr t, ref BufferDesc d, IntPtr data, out IntPtr r);
        delegate int CreateTextureFn(IntPtr t, ref TextureDesc d, IntPtr data, out IntPtr r);
        delegate int CreateViewFn(IntPtr t, IntPtr resource, IntPtr desc, out IntPtr r);
        delegate int CreateShaderFn(IntPtr t, IntPtr code, IntPtr size, IntPtr linkage, out IntPtr r);
        delegate int CreateQueryFn(IntPtr t, ref QueryDesc d, out IntPtr r);
        delegate void SetShader(IntPtr t, IntPtr shader, IntPtr instances, uint count);
        delegate void SetViews(IntPtr t, uint start, uint count, IntPtr[] views, IntPtr counts);
        delegate void SetList(IntPtr t, uint start, uint count, IntPtr[] items);
        delegate void SetTargetsFn(IntPtr t, uint count, IntPtr[] targets, IntPtr depth);
        delegate void DispatchFn(IntPtr t, uint x, uint y, uint z);
        delegate void DrawFn(IntPtr t, uint count, uint start);
        delegate void TopologyFn(IntPtr t, uint topology);
        delegate void ViewportFn(IntPtr t, uint count, ref Viewport v);
        delegate void UpdateFn(IntPtr t, IntPtr resource, uint sub, IntPtr box, IntPtr data, uint row, uint depth);
        delegate void VoidOne(IntPtr t, IntPtr a);
        delegate void VoidNone(IntPtr t);
        delegate int GetDataFn(IntPtr t, IntPtr query, out int data, uint size, uint flags);
        delegate void ClearUavFn(IntPtr t, IntPtr view, uint[] values);
        delegate void CopyFn(IntPtr t, IntPtr target, IntPtr source);
        delegate int MapFn(IntPtr t, IntPtr resource, uint sub, uint type, uint flags, out Mapped m);
        delegate void UnmapFn(IntPtr t, IntPtr resource, uint sub);
    }

    /// <summary>A card's last benchmark on this PC.</summary>
    public sealed class GpuScore
    {
        public string Card = "", At = "";
        public double Fps, Math, Memory;
        public string When() { DateTime t; return DateTime.TryParse(At, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out t) ? t.ToString("d MMM yyyy", CultureInfo.CurrentCulture) : "earlier"; }
    }
}
