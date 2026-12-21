using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace TweakBench.Tools
{
    /// <summary>One process as Windows lists it (NtQuerySystemInformation; no administrator rights needed).</summary>
    public sealed class ProcInfo
    {
        public int Pid, ParentPid, Threads;
        /// <summary>Image name as Windows reports it, for example "Vortex.exe". "Idle" for process 0.</summary>
        public string Image = "";
        /// <summary>When it started (FILETIME, UTC). With the pid it identifies the process, because pids are reused.</summary>
        public long CreateTime;
        /// <summary>Processor time used so far, user plus kernel (100 ns units).</summary>
        public long CpuTime;
        /// <summary>Private working set in bytes: Task Manager's "Memory" column.</summary>
        public long Memory;
        /// <summary>Bytes received and sent since it started, traffic inside this PC included; -1 when Windows does not say (<see cref="NetCounters"/>).</summary>
        public long NetIn = -1, NetOut = -1;
    }

    /// <summary>Every process at one moment, plus the processor's idle time (for the total).</summary>
    public sealed class ProcSnapshot
    {
        public DateTime Time;
        /// <summary>Stopwatch timestamp of the read (wall clock changes do not matter).</summary>
        public long Clock;
        /// <summary>Idle time of all logical processors together (100 ns units).</summary>
        public long IdleTime;
        public List<ProcInfo> Procs = new List<ProcInfo>();
    }

    /// <summary>One graphics card at one moment. Watts come from NVIDIA's NVML (NaN on other cards).</summary>
    public sealed class GpuReading
    {
        public string Name = "";
        public double Watts = double.NaN, MaxWatts = double.NaN, Util = double.NaN, LimitW = double.NaN;
        public string Short { get { return ResourceNames.ShortGpu(Name); } }
    }

    /// <summary>One process inside an app, for the details list and the End button.</summary>
    public sealed class ProcUse
    {
        public int Pid;
        public long CreateTime;
        public string Image = "";
        public double Cpu, Gpu;
        public long Memory, GpuMemory;
        /// <summary>Network use in Mbps (download, upload); NaN when it is not known.</summary>
        public double NetDown = double.NaN, NetUp = double.NaN;
        public double Net { get { return NetDown + NetUp; } }
    }

    /// <summary>An app: its processes added up (a browser's tabs, an Electron app's helpers, WebView2 under the app that hosts it).</summary>
    public sealed class AppUse
    {
        /// <summary>Lower-case image name without ".exe": what processes are grouped by.</summary>
        public string Key = "";
        /// <summary>Friendly name: "Chrome" for chrome.exe, "Windows services" for svchost.exe.</summary>
        public string Name = "";
        public string Image = "";
        /// <summary>Share of the whole processor (100 = every core busy).</summary>
        public double Cpu;
        /// <summary>Busiest graphics engine use on its busiest card (Task Manager's GPU column).</summary>
        public double Gpu;
        /// <summary>Short name of that card ("RTX 3070"); empty when it used none.</summary>
        public string GpuCard = "";
        public long Memory, GpuMemory;
        /// <summary>Network use in Mbps, its processes added up; NaN when none of them could be read.</summary>
        public double NetDown = double.NaN, NetUp = double.NaN;
        public double Net { get { return NetDown + NetUp; } }
        public int Processes;
        public List<ProcUse> Procs = new List<ProcUse>();
    }

    /// <summary>The whole PC at one moment: totals, cards and every app.</summary>
    public sealed class ResourceSample
    {
        public DateTime Time;
        /// <summary>False for the first read, which has nothing to compare with (processor shares need two reads).</summary>
        public bool HasCpu;
        public double Cpu;
        public long MemUsedMb, MemTotalMb;
        /// <summary>What the network adapters carried, in Mbps (NaN when not known). Unlike the apps' numbers it leaves out traffic inside this PC.</summary>
        public double NetDown = double.NaN, NetUp = double.NaN;
        /// <summary>True when Windows reports network use per process (Windows 11 24H2 and later).</summary>
        public bool HasNet;
        public List<GpuReading> Gpus = new List<GpuReading>();
        public List<AppUse> Apps = new List<AppUse>();
    }

    /// <summary>Reads every process in one call (NtQuerySystemInformation, SystemProcessInformation): what Task Manager does, and cheap.</summary>
    public static class ProcReader
    {
        [DllImport("ntdll.dll")] static extern int NtQuerySystemInformation(int infoClass, IntPtr buffer, int length, out int returned);

        const int SystemProcessInformation = 5;
        const int StatusInfoLengthMismatch = unchecked((int)0xC0000004);
        static int bufferSize = 1 << 20;

        public static ProcSnapshot Read()
        {
            for (int attempt = 0; attempt < 6; attempt++)
            {
                int size = bufferSize;
                IntPtr buffer = Marshal.AllocHGlobal(size);
                try
                {
                    int returned;
                    int status = NtQuerySystemInformation(SystemProcessInformation, buffer, size, out returned);
                    if (status == StatusInfoLengthMismatch) { bufferSize = Math.Max(size * 2, returned + (256 << 10)); continue; }
                    if (status != 0) throw new InvalidOperationException("Windows did not list the processes (0x" + status.ToString("X8", CultureInfo.InvariantCulture) + ").");
                    return Parse(buffer);
                }
                finally { Marshal.FreeHGlobal(buffer); }
            }
            throw new InvalidOperationException("The process list kept growing while it was read.");
        }

        // SYSTEM_PROCESS_INFORMATION on 64-bit Windows.
        static ProcSnapshot Parse(IntPtr buffer)
        {
            var snap = new ProcSnapshot { Time = DateTime.Now, Clock = Stopwatch.GetTimestamp() };
            long offset = 0;
            while (true)
            {
                IntPtr p = new IntPtr(buffer.ToInt64() + offset);
                int next = Marshal.ReadInt32(p, 0);
                var info = new ProcInfo
                {
                    Threads = Marshal.ReadInt32(p, 4),
                    Memory = Marshal.ReadInt64(p, 8),
                    CreateTime = Marshal.ReadInt64(p, 32),
                    CpuTime = Marshal.ReadInt64(p, 40) + Marshal.ReadInt64(p, 48),
                    Pid = (int)Marshal.ReadIntPtr(p, 80).ToInt64(),
                    ParentPid = (int)Marshal.ReadIntPtr(p, 88).ToInt64(),
                };
                int nameBytes = (ushort)Marshal.ReadInt16(p, 56);
                IntPtr name = Marshal.ReadIntPtr(p, 64);
                info.Image = name == IntPtr.Zero || nameBytes == 0 ? (info.Pid == 0 ? "Idle" : "") : Marshal.PtrToStringUni(name, nameBytes / 2);
                if (info.Pid == 0) snap.IdleTime = info.CpuTime;
                else snap.Procs.Add(info);
                if (next == 0) break;
                offset += (uint)next;
            }
            return snap;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct MemoryStatusEx
        {
            public uint Length, Load;
            public ulong TotalPhys, AvailPhys, TotalPageFile, AvailPageFile, TotalVirtual, AvailVirtual, AvailExtendedVirtual;
        }
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx status);

        /// <summary>Memory in use and installed, in MB (0 and 0 when Windows does not say).</summary>
        public static void Memory(out long usedMb, out long totalMb)
        {
            var m = new MemoryStatusEx { Length = (uint)Marshal.SizeOf(typeof(MemoryStatusEx)) };
            if (!GlobalMemoryStatusEx(ref m)) { usedMb = totalMb = 0; return; }
            totalMb = (long)(m.TotalPhys >> 20);
            usedMb = (long)((m.TotalPhys - m.AvailPhys) >> 20);
        }
    }

    /// <summary>
    /// Network bytes per process from Windows' own counters (NtQueryInformationProcess, ProcessNetworkIoCounters: Windows 11 24H2 and later).
    /// Works without administrator rights for the user's own programs; Windows' services and other users' programs only say when Tweak Bench runs
    /// as administrator. The counts include traffic between programs on this PC (127.0.0.1).
    /// </summary>
    public static class NetCounters
    {
        [StructLayout(LayoutKind.Sequential)] struct Counters { public long BytesIn, BytesOut; }
        [DllImport("ntdll.dll")] static extern int NtQueryInformationProcess(IntPtr process, int infoClass, out Counters info, int length, IntPtr returned);
        [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr handle);
        const int ProcessNetworkIoCounters = 114;
        const uint QueryLimitedInformation = 0x1000;

        static bool? supported;

        /// <summary>Whether this Windows version keeps the counters (asked once, about this process).</summary>
        public static bool Supported
        {
            get
            {
                if (!supported.HasValue)
                {
                    long i, o;
                    using (var me = Process.GetCurrentProcess()) supported = Read(me.Id, out i, out o);
                }
                return supported.Value;
            }
        }

        static bool Read(int pid, out long bytesIn, out long bytesOut)
        {
            bytesIn = bytesOut = -1;
            IntPtr h = OpenProcess(QueryLimitedInformation, false, pid);
            if (h == IntPtr.Zero) return false;
            try
            {
                Counters c;
                if (NtQueryInformationProcess(h, ProcessNetworkIoCounters, out c, Marshal.SizeOf(typeof(Counters)), IntPtr.Zero) != 0) return false;
                bytesIn = c.BytesIn; bytesOut = c.BytesOut;
                return true;
            }
            finally { CloseHandle(h); }
        }

        /// <summary>Fills in every process's counters; the ones Windows does not answer for stay -1.</summary>
        public static void Fill(ProcSnapshot snap)
        {
            if (!Supported) return;
            foreach (var p in snap.Procs)
            {
                if (p.Pid <= 4) continue;
                long i, o;
                if (Read(p.Pid, out i, out o)) { p.NetIn = i; p.NetOut = o; }
            }
        }

        /// <summary>Mbps from two counts (0 when the count went back).</summary>
        public static double Mbps(long before, long after, double seconds) { return seconds <= 0 ? double.NaN : Math.Max(0, after - before) * 8 / 1e6 / seconds; }
    }

    /// <summary>What the PC's own network adapters carried (Ethernet and Wi-Fi with a gateway; virtual adapters would count the same traffic twice).</summary>
    public sealed class AdapterTotals
    {
        List<NetworkInterface> adapters;
        DateTime listed = DateTime.MinValue;
        readonly Dictionary<string, long[]> before = new Dictionary<string, long[]>();
        long clock;

        static bool Counts(NetworkInterface n)
        {
            if (n.OperationalStatus != OperationalStatus.Up || n.NetworkInterfaceType == NetworkInterfaceType.Loopback || n.NetworkInterfaceType == NetworkInterfaceType.Tunnel) return false;
            string d = n.Description + " " + n.Name;
            foreach (string s in new[] { "virtual", "vethernet", "hyper-v", "vpn", "tap-", "wintun", "wireguard" })
                if (d.IndexOf(s, StringComparison.OrdinalIgnoreCase) >= 0) return false;
            return n.GetIPProperties().GatewayAddresses.Count > 0;
        }

        /// <summary>Mbps since the last call (NaN on the first call, and when no adapter answers). Never throws.</summary>
        public void Read(out double down, out double up)
        {
            down = up = double.NaN;
            try
            {
                if (adapters == null || DateTime.Now - listed > TimeSpan.FromMinutes(1)) { adapters = NetworkInterface.GetAllNetworkInterfaces().Where(Counts).ToList(); listed = DateTime.Now; }
                long now = Stopwatch.GetTimestamp();
                double seconds = clock == 0 ? 0 : (now - clock) / (double)Stopwatch.Frequency;
                clock = now;
                foreach (var n in adapters)
                {
                    var s = n.GetIPStatistics();
                    long[] old;
                    if (seconds > 0 && before.TryGetValue(n.Id, out old))
                    {
                        down = (double.IsNaN(down) ? 0 : down) + NetCounters.Mbps(old[0], s.BytesReceived, seconds);
                        up = (double.IsNaN(up) ? 0 : up) + NetCounters.Mbps(old[1], s.BytesSent, seconds);
                    }
                    before[n.Id] = new[] { s.BytesReceived, s.BytesSent };
                }
            }
            catch (Exception) { adapters = null; }
        }
    }

    /// <summary>
    /// Graphics use per process from Windows' own counters (\GPU Engine(*)\Utilization Percentage and \GPU Process Memory(*)\Dedicated Usage
    /// and Local Usage), through PDH. No administrator rights. The first read of a query has no percentages yet.
    /// </summary>
    public sealed class GpuCounters : IDisposable
    {
        [DllImport("pdh.dll", CharSet = CharSet.Unicode)] static extern int PdhOpenQueryW(string source, IntPtr user, out IntPtr query);
        [DllImport("pdh.dll", CharSet = CharSet.Unicode)] static extern int PdhAddEnglishCounterW(IntPtr query, string path, IntPtr user, out IntPtr counter);
        [DllImport("pdh.dll")] static extern int PdhCollectQueryData(IntPtr query);
        [DllImport("pdh.dll", CharSet = CharSet.Unicode)] static extern int PdhGetFormattedCounterArrayW(IntPtr counter, uint format, ref uint size, out uint count, IntPtr items);
        [DllImport("pdh.dll")] static extern int PdhCloseQuery(IntPtr query);

        const uint FmtDouble = 0x200, FmtNoCap100 = 0x8000;
        const int PdhMoreData = unchecked((int)0x800007D2);

        IntPtr query, engines, memory, resident;

        GpuCounters() { }

        /// <summary>Opens the counters, or returns null when this Windows has none (no WDDM 2 graphics driver).</summary>
        public static GpuCounters TryOpen()
        {
            var g = new GpuCounters();
            try
            {
                if (PdhOpenQueryW(null, IntPtr.Zero, out g.query) != 0) return null;
                if (PdhAddEnglishCounterW(g.query, @"\GPU Engine(*)\Utilization Percentage", IntPtr.Zero, out g.engines) != 0) { g.Dispose(); return null; }
                if (PdhAddEnglishCounterW(g.query, @"\GPU Process Memory(*)\Dedicated Usage", IntPtr.Zero, out g.memory) != 0) g.memory = IntPtr.Zero;
                if (PdhAddEnglishCounterW(g.query, @"\GPU Process Memory(*)\Local Usage", IntPtr.Zero, out g.resident) != 0) g.resident = IntPtr.Zero;
                PdhCollectQueryData(g.query);
                return g;
            }
            catch (Exception) { g.Dispose(); return null; }
        }

        /// <summary>Reads graphics use and video memory (instance name = value). Empty lists when nothing is ready yet.</summary>
        public void Read(out List<KeyValuePair<string, double>> engineItems, out List<KeyValuePair<string, double>> memoryItems)
        {
            engineItems = new List<KeyValuePair<string, double>>();
            memoryItems = new List<KeyValuePair<string, double>>();
            if (query == IntPtr.Zero || PdhCollectQueryData(query) != 0) return;
            engineItems = Items(engines, FmtDouble | FmtNoCap100);
            if (memory != IntPtr.Zero) memoryItems = Items(memory, FmtDouble | FmtNoCap100);
            if (resident != IntPtr.Zero) memoryItems = Smaller(memoryItems, Items(resident, FmtDouble | FmtNoCap100));
        }

        static List<KeyValuePair<string, double>> Items(IntPtr counter, uint format)
        {
            var list = new List<KeyValuePair<string, double>>();
            uint size = 0, count;
            int status = PdhGetFormattedCounterArrayW(counter, format, ref size, out count, IntPtr.Zero);
            if (status != PdhMoreData || size == 0) return list;
            IntPtr buffer = Marshal.AllocHGlobal((int)size);
            try
            {
                if (PdhGetFormattedCounterArrayW(counter, format, ref size, out count, buffer) != 0) return list;
                // PDH_FMT_COUNTERVALUE_ITEM_W: name pointer, then CStatus (4 bytes + 4 padding) and the double.
                for (int i = 0; i < count; i++)
                {
                    IntPtr item = new IntPtr(buffer.ToInt64() + i * 24L);
                    uint cstatus = (uint)Marshal.ReadInt32(item, 8);
                    if (cstatus > 1) continue;     // PDH_CSTATUS_VALID_DATA or NEW_DATA only
                    string name = Marshal.PtrToStringUni(Marshal.ReadIntPtr(item, 0));
                    double value = BitConverter.Int64BitsToDouble(Marshal.ReadInt64(item, 16));
                    if (name != null && !double.IsNaN(value)) list.Add(new KeyValuePair<string, double>(name, value));
                }
            }
            finally { Marshal.FreeHGlobal(buffer); }
            return list;
        }

        public void Dispose()
        {
            if (query != IntPtr.Zero) { try { PdhCloseQuery(query); } catch (Exception) { } query = IntPtr.Zero; }
        }

        // ------------------------------------------------------------------ pure parsing (unit-tested)

        static readonly Regex EnginePattern = new Regex(@"^pid_(\d+)_luid_(0x[0-9a-f]+_0x[0-9a-f]+)_phys_(\d+)_eng_(\d+)_engtype_(.*)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        static readonly Regex MemoryPattern = new Regex(@"^pid_(\d+)_luid_(0x[0-9a-f]+_0x[0-9a-f]+)_phys_(\d+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        /// <summary>"pid_3048_luid_0x00000000_0x000190a9_phys_0_eng_0_engtype_3D" -> 3048, "0x00000000_0x000190a9", "0_0" (physical adapter and engine).</summary>
        public static bool ParseEngine(string instance, out int pid, out string luid, out string engine)
        {
            pid = 0; luid = engine = "";
            var m = EnginePattern.Match(instance ?? "");
            if (!m.Success || !int.TryParse(m.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out pid)) return false;
            luid = m.Groups[2].Value.ToLowerInvariant();
            engine = m.Groups[3].Value + "_" + m.Groups[4].Value;
            return true;
        }

        /// <summary>
        /// Per process and card: the busiest engine's use (a process's instances on one engine add up first). This is how Task Manager
        /// shows a process's GPU: 3D at 90% and video decode at 10% is 90%, not 100%.
        /// </summary>
        public static Dictionary<int, Dictionary<string, double>> ByPid(IEnumerable<KeyValuePair<string, double>> engineItems)
        {
            var sums = new Dictionary<int, Dictionary<string, double>>();     // pid -> "luid|engine" -> sum
            foreach (var kv in engineItems)
            {
                int pid; string luid, engine;
                if (kv.Value <= 0 || !ParseEngine(kv.Key, out pid, out luid, out engine)) continue;
                Dictionary<string, double> d;
                if (!sums.TryGetValue(pid, out d)) sums[pid] = d = new Dictionary<string, double>();
                string k = luid + "|" + engine;
                double v;
                d.TryGetValue(k, out v);
                d[k] = v + kv.Value;
            }
            var result = new Dictionary<int, Dictionary<string, double>>();
            foreach (var p in sums)
            {
                var byLuid = new Dictionary<string, double>();
                foreach (var kv in p.Value)
                {
                    string luid = kv.Key.Substring(0, kv.Key.IndexOf('|'));
                    double v;
                    byLuid.TryGetValue(luid, out v);
                    byLuid[luid] = Math.Max(v, Math.Min(100, kv.Value));
                }
                result[p.Key] = byLuid;
            }
            return result;
        }

        /// <summary>Per card: the busiest engine, all processes added up (at most 100).</summary>
        public static Dictionary<string, double> ByAdapter(IEnumerable<KeyValuePair<string, double>> engineItems)
        {
            var sums = new Dictionary<string, double>();
            foreach (var kv in engineItems)
            {
                int pid; string luid, engine;
                if (kv.Value <= 0 || !ParseEngine(kv.Key, out pid, out luid, out engine)) continue;
                double v;
                sums.TryGetValue(luid + "|" + engine, out v);
                sums[luid + "|" + engine] = v + kv.Value;
            }
            var result = new Dictionary<string, double>();
            foreach (var kv in sums)
            {
                string luid = kv.Key.Substring(0, kv.Key.IndexOf('|'));
                double v;
                result.TryGetValue(luid, out v);
                result[luid] = Math.Max(v, Math.Min(100, kv.Value));
            }
            return result;
        }

        /// <summary>
        /// The smaller of the two video memory counters for each process and card. Windows' Dedicated Usage can keep growing for a program that
        /// runs for days (terabytes on a 32 GB card; Task Manager shows the same number), while Local Usage is what is really on the card. On
        /// built-in graphics it is the other way round: Local Usage includes ordinary memory. An instance missing from the second list is kept.
        /// </summary>
        public static List<KeyValuePair<string, double>> Smaller(List<KeyValuePair<string, double>> dedicated, List<KeyValuePair<string, double>> local)
        {
            var other = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            foreach (var kv in local) other[kv.Key] = kv.Value;
            double v;
            return dedicated.Select(kv => other.TryGetValue(kv.Key, out v) && v < kv.Value ? new KeyValuePair<string, double>(kv.Key, v) : kv).ToList();
        }

        /// <summary>Dedicated video memory per process, all cards added up (bytes).</summary>
        public static Dictionary<int, long> MemoryByPid(IEnumerable<KeyValuePair<string, double>> memoryItems)
        {
            var d = new Dictionary<int, long>();
            foreach (var kv in memoryItems)
            {
                var m = MemoryPattern.Match(kv.Key ?? "");
                int pid;
                if (!m.Success || kv.Value <= 0 || !int.TryParse(m.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out pid)) continue;
                long v;
                d.TryGetValue(pid, out v);
                d[pid] = v + (long)kv.Value;
            }
            return d;
        }
    }

    /// <summary>Names of the graphics adapters by LUID (DXGI), so a counter's "luid_0x..." can say "RTX 3070".</summary>
    public static class GpuAdapters
    {
        [DllImport("dxgi.dll")] static extern int CreateDXGIFactory1(ref Guid riid, out IntPtr factory);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int EnumAdapters1Fn(IntPtr self, uint index, out IntPtr adapter);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int GetDesc1Fn(IntPtr self, IntPtr desc);

        const int NotFound = unchecked((int)0x887A0002);

        /// <summary>LUID text as the counters write it ("0x00000000_0x000190a9") = adapter name. Software adapters are left out. Never throws.</summary>
        public static Dictionary<string, string> Read()
        {
            var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            IntPtr factory = IntPtr.Zero;
            try
            {
                Guid iid = new Guid("770aae78-f26f-4dba-a829-253c83d1b387");   // IDXGIFactory1
                if (CreateDXGIFactory1(ref iid, out factory) != 0 || factory == IntPtr.Zero) return d;
                var enumAdapters = (EnumAdapters1Fn)Marshal.GetDelegateForFunctionPointer(Marshal.ReadIntPtr(Marshal.ReadIntPtr(factory), 12 * IntPtr.Size), typeof(EnumAdapters1Fn));
                IntPtr desc = Marshal.AllocHGlobal(512);
                try
                {
                    for (uint i = 0; i < 16; i++)
                    {
                        IntPtr adapter;
                        int hr = enumAdapters(factory, i, out adapter);
                        if (hr == NotFound || hr != 0 || adapter == IntPtr.Zero) break;
                        try
                        {
                            var getDesc = (GetDesc1Fn)Marshal.GetDelegateForFunctionPointer(Marshal.ReadIntPtr(Marshal.ReadIntPtr(adapter), 10 * IntPtr.Size), typeof(GetDesc1Fn));
                            if (getDesc(adapter, desc) != 0) continue;
                            // DXGI_ADAPTER_DESC1: Description[128], 4 UINTs, 3 SIZE_Ts, LUID (low, high), Flags.
                            string name = Marshal.PtrToStringUni(desc, 128).TrimEnd('\0').Trim();
                            uint low = (uint)Marshal.ReadInt32(desc, 296);
                            uint high = (uint)Marshal.ReadInt32(desc, 300);
                            uint flags = (uint)Marshal.ReadInt32(desc, 304);
                            if ((flags & 2) != 0) continue;    // DXGI_ADAPTER_FLAG_SOFTWARE (Microsoft Basic Render Driver)
                            d[Luid(high, low)] = name;
                        }
                        finally { Marshal.Release(adapter); }
                    }
                }
                finally { Marshal.FreeHGlobal(desc); }
            }
            catch (Exception) { }
            finally { if (factory != IntPtr.Zero) Marshal.Release(factory); }
            return d;
        }

        public static string Luid(uint high, uint low)
        {
            return "0x" + high.ToString("x8", CultureInfo.InvariantCulture) + "_0x" + low.ToString("x8", CultureInfo.InvariantCulture);
        }
    }

    /// <summary>NVIDIA's management library (nvml.dll, installed with the driver): power draw and load per card, read in microseconds. No administrator rights.</summary>
    public static class Nvml
    {
        [DllImport("nvml.dll", EntryPoint = "nvmlInit_v2")] static extern int Init();
        [DllImport("nvml.dll", EntryPoint = "nvmlDeviceGetCount_v2")] static extern int GetCount(out uint count);
        [DllImport("nvml.dll", EntryPoint = "nvmlDeviceGetHandleByIndex_v2")] static extern int GetHandle(uint index, out IntPtr device);
        [DllImport("nvml.dll", EntryPoint = "nvmlDeviceGetName")] static extern int GetName(IntPtr device, byte[] name, uint length);
        [DllImport("nvml.dll", EntryPoint = "nvmlDeviceGetPowerUsage")] static extern int GetPower(IntPtr device, out uint milliwatts);
        [DllImport("nvml.dll", EntryPoint = "nvmlDeviceGetEnforcedPowerLimit")] static extern int GetLimit(IntPtr device, out uint milliwatts);
        [DllImport("nvml.dll", EntryPoint = "nvmlDeviceGetUtilizationRates")] static extern int GetUtil(IntPtr device, out Utilization u);
        [StructLayout(LayoutKind.Sequential)] struct Utilization { public uint Gpu, Memory; }

        static readonly object gate = new object();
        static bool tried, ok;
        static List<KeyValuePair<IntPtr, string>> devices = new List<KeyValuePair<IntPtr, string>>();

        /// <summary>Why there are no watts, or null when NVML works.</summary>
        public static string Problem { get; private set; }

        static bool Ready()
        {
            if (tried) return ok;
            tried = true;
            try
            {
                int r = Init();
                if (r != 0) { Problem = "The NVIDIA driver's management library did not start (code " + r + ")."; return false; }
                uint n;
                if (GetCount(out n) != 0) { Problem = "The NVIDIA driver did not list its cards."; return false; }
                for (uint i = 0; i < n; i++)
                {
                    IntPtr dev;
                    if (GetHandle(i, out dev) != 0) continue;
                    var buf = new byte[96];
                    string name = GetName(dev, buf, (uint)buf.Length) == 0 ? Encoding.UTF8.GetString(buf).TrimEnd('\0').Trim() : "NVIDIA card " + i;
                    devices.Add(new KeyValuePair<IntPtr, string>(dev, name));
                }
                ok = true;
            }
            catch (DllNotFoundException) { Problem = "No NVIDIA driver (nvml.dll) was found, so card power is not recorded."; }
            catch (EntryPointNotFoundException) { Problem = "The NVIDIA driver is too old to report card power."; }
            catch (Exception ex) { Problem = ex.Message; }
            return ok;
        }

        /// <summary>Every NVIDIA card's draw, load and enforced limit now. Empty without an NVIDIA driver. Never throws.</summary>
        public static List<GpuReading> Read()
        {
            var list = new List<GpuReading>();
            lock (gate)
            {
                if (!Ready()) return list;
                foreach (var d in devices)
                {
                    var g = new GpuReading { Name = d.Value };
                    try
                    {
                        uint mw;
                        if (GetPower(d.Key, out mw) == 0) g.Watts = g.MaxWatts = mw / 1000.0;
                        if (GetLimit(d.Key, out mw) == 0) g.LimitW = mw / 1000.0;
                        Utilization u;
                        if (GetUtil(d.Key, out u) == 0) g.Util = u.Gpu;
                    }
                    catch (Exception) { }
                    list.Add(g);
                }
            }
            return list;
        }
    }

    /// <summary>Friendly app names and the grouping rules (pure apart from <see cref="AppNames"/>'s file lookups).</summary>
    public static class ResourceNames
    {
        /// <summary>Helper processes that belong to the app that started them, whatever it is (WebView2 inside Teams, Widgets, Outlook...).</summary>
        static readonly HashSet<string> Hosted = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "msedgewebview2", "cefsharp.browsersubprocess", "crashpad_handler" };

        /// <summary>Windows' own processes, which End never offers (ending them crashes or signs out Windows).</summary>
        static readonly HashSet<string> Critical = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "system", "secure system", "registry", "memory compression", "idle", "smss", "csrss", "wininit", "winlogon", "services", "lsass", "lsaiso",
            "svchost", "dwm", "fontdrvhost", "explorer", "sihost", "ctfmon", "msmpeng", "nissrv", "securityhealthservice", "audiodg", "spoolsv", "wudfhost", "conhost",
        };

        /// <summary>Windows' own processes, whose descriptions a normal-rights program often cannot read.</summary>
        static readonly Dictionary<string, string> WindowsNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "dwm", "Desktop Window Manager" }, { "csrss", "Client Server Runtime" }, { "lsass", "Local Security Authority" }, { "wininit", "Windows Start-Up" },
            { "winlogon", "Windows Logon" }, { "services", "Services and Controller" }, { "smss", "Windows Session Manager" }, { "audiodg", "Windows Audio" },
            { "fontdrvhost", "Font Driver Host" }, { "registry", "Windows (Registry)" }, { "memory compression", "Windows (Memory Compression)" },
            { "searchindexer", "Windows Search Indexer" }, { "wmiprvse", "WMI Provider Host" }, { "spoolsv", "Print Spooler" }, { "secure system", "Windows (Secure System)" },
        };

        /// <summary>"Vortex.exe" -> "vortex". The key processes are grouped by.</summary>
        public static string Key(string image)
        {
            string n = (image ?? "").Trim();
            if (n.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) n = n.Substring(0, n.Length - 4);
            return n.ToLowerInvariant();
        }

        public static bool IsHosted(string key) { return Hosted.Contains(key ?? ""); }

        /// <summary>Why this app cannot be ended from Tweak Bench, or null when it can.</summary>
        public static string CannotEnd(string key, bool includesSelf)
        {
            if (includesSelf) return "This is Tweak Bench itself. Close it from its window instead.";
            if (Critical.Contains(key ?? "")) return "This is part of Windows. Ending it can crash Windows or sign you out, so Tweak Bench does not offer it.";
            return null;
        }

        /// <summary>"NVIDIA GeForce RTX 5090" -> "RTX 5090"; "AMD Radeon(TM) Graphics" -> "Radeon Graphics".</summary>
        public static string ShortGpu(string name)
        {
            string n = name ?? "";
            foreach (string s in new[] { "(TM)", "(R)", "(tm)", "(r)", "™", "®" }) n = n.Replace(s, "");
            foreach (string s in new[] { "NVIDIA ", "GeForce ", "AMD ", "Intel ", "Microsoft " })
                if (n.StartsWith(s, StringComparison.OrdinalIgnoreCase)) n = n.Substring(s.Length);
            n = Regex.Replace(n, @"\s+", " ").Trim();
            return n.Length == 0 ? (name ?? "").Trim() : n;
        }

        /// <summary>Best name for an app: the known name, else the program's own description (Task Manager's), else the image name.</summary>
        public static string Pick(string image, string description, string product)
        {
            string key = Key(image);
            string bare = (image ?? "").EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? image.Substring(0, image.Length - 4) : (image ?? "");
            string windows;
            if (WindowsNames.TryGetValue(key, out windows)) return windows;
            string known = NetActivity.FriendlyName(bare);
            if (!string.Equals(known, bare, StringComparison.Ordinal)) return known;
            foreach (string candidate in new[] { description, product })
            {
                string c = (candidate ?? "").Trim();
                if (c.Length == 0 || c.Length > 60) continue;
                if (c.Equals("Electron", StringComparison.OrdinalIgnoreCase) || c.Equals("Chromium", StringComparison.OrdinalIgnoreCase)) continue;
                return c;
            }
            return bare.Length > 0 ? bare : key;
        }

        /// <summary>
        /// Groups processes into apps and works out each one's processor share between two reads. A process is put in the app of its image
        /// name, except WebView2 and similar helpers, which count for the app that started them. <paramref name="name"/> gives the friendly
        /// name of a process's app (called once per app).
        /// </summary>
        public static List<AppUse> Group(ProcSnapshot prev, ProcSnapshot cur, int cpus, Dictionary<int, Dictionary<string, double>> gpuByPid,
            Dictionary<int, long> gpuMemByPid, Dictionary<string, string> adapterNames, Func<ProcInfo, string> name)
        {
            double seconds = prev == null ? 0 : (cur.Clock - prev.Clock) / (double)Stopwatch.Frequency;
            double capacity = seconds * 1e7 * Math.Max(1, cpus);
            var before = new Dictionary<int, ProcInfo>();
            if (prev != null) foreach (var p in prev.Procs) before[p.Pid] = p;
            var byPid = new Dictionary<int, ProcInfo>();
            foreach (var p in cur.Procs) byPid[p.Pid] = p;

            var apps = new Dictionary<string, AppUse>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in cur.Procs)
            {
                if (p.Pid == 0) continue;
                // The owner: walk up through hosted helpers to the app that started them (parent must be older: pids are reused).
                ProcInfo owner = p;
                for (int depth = 0; depth < 8 && IsHosted(Key(owner.Image)); depth++)
                {
                    ProcInfo parent;
                    if (!byPid.TryGetValue(owner.ParentPid, out parent) || parent.CreateTime > owner.CreateTime || parent.Pid == owner.Pid) break;
                    owner = parent;
                }
                string key = Key(owner.Image);
                if (key.Length == 0) key = "pid " + p.Pid;

                var use = new ProcUse { Pid = p.Pid, CreateTime = p.CreateTime, Image = p.Image, Memory = p.Memory };
                if (capacity > 0)
                {
                    ProcInfo old;
                    bool same = before.TryGetValue(p.Pid, out old) && old.CreateTime == p.CreateTime;
                    bool started = !same && p.CreateTime > 0 && DateTime.FromFileTimeUtc(p.CreateTime) >= prev.Time.ToUniversalTime();
                    long delta = same ? p.CpuTime - old.CpuTime : started ? p.CpuTime : 0;
                    use.Cpu = Math.Max(0, Math.Min(100, delta / capacity * 100));
                    if (p.NetIn >= 0 && (same ? old.NetIn >= 0 : started))
                    {
                        use.NetDown = NetCounters.Mbps(same ? old.NetIn : 0, p.NetIn, seconds);
                        use.NetUp = NetCounters.Mbps(same ? old.NetOut : 0, p.NetOut, seconds);
                    }
                }
                string card = "";
                Dictionary<string, double> g;
                if (gpuByPid != null && gpuByPid.TryGetValue(p.Pid, out g) && g.Count > 0)
                {
                    var top = g.OrderByDescending(kv => kv.Value).First();
                    use.Gpu = top.Value;
                    string adapter;
                    card = adapterNames != null && adapterNames.TryGetValue(top.Key, out adapter) ? ShortGpu(adapter) : "";
                }
                long vram;
                if (gpuMemByPid != null && gpuMemByPid.TryGetValue(p.Pid, out vram)) use.GpuMemory = vram;

                AppUse app;
                if (!apps.TryGetValue(key, out app))
                    apps[key] = app = new AppUse { Key = key, Image = owner.Image, Name = name != null ? name(owner) : owner.Image };
                app.Procs.Add(use);
                app.Processes++;
                app.Cpu += use.Cpu;
                app.Memory += use.Memory;
                app.GpuMemory += use.GpuMemory;
                if (!double.IsNaN(use.Net))
                {
                    app.NetDown = (double.IsNaN(app.NetDown) ? 0 : app.NetDown) + use.NetDown;
                    app.NetUp = (double.IsNaN(app.NetUp) ? 0 : app.NetUp) + use.NetUp;
                }
                if (use.Gpu > app.Gpu) { app.Gpu = use.Gpu; if (card.Length > 0) app.GpuCard = card; }
            }
            foreach (var a in apps.Values)
            {
                a.Cpu = Math.Min(100, a.Cpu);
                a.Gpu = Math.Min(100, a.Gpu);
                a.Procs = a.Procs.OrderByDescending(x => x.Cpu).ThenByDescending(x => x.Memory).ToList();
            }
            return apps.Values.ToList();
        }

        /// <summary>Total processor use between two reads, from the idle time (0 to 100).</summary>
        public static double TotalCpu(ProcSnapshot prev, ProcSnapshot cur, int cpus)
        {
            if (prev == null) return 0;
            double seconds = (cur.Clock - prev.Clock) / (double)Stopwatch.Frequency;
            if (seconds <= 0) return 0;
            double idle = (cur.IdleTime - prev.IdleTime) / (seconds * 1e7 * Math.Max(1, cpus)) * 100;
            return Math.Max(0, Math.Min(100, 100 - idle));
        }
    }

    /// <summary>Remembers each app's friendly name (one file lookup per image name).</summary>
    public sealed class AppNames
    {
        [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool QueryFullProcessImageNameW(IntPtr process, int flags, StringBuilder name, ref int size);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr handle);
        const uint QueryLimitedInformation = 0x1000;

        readonly Dictionary<string, string> names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        public string Of(ProcInfo p)
        {
            string key = ResourceNames.Key(p.Image);
            string n;
            if (names.TryGetValue(key, out n)) return n;
            string description = null, product = null;
            string path = PathOf(p.Pid);
            if (path != null)
                try { var v = FileVersionInfo.GetVersionInfo(path); description = v.FileDescription; product = v.ProductName; } catch (Exception) { }
            n = ResourceNames.Pick(p.Image, description, product);
            if (path != null || names.Count < 2000) names[key] = n;
            return n;
        }

        /// <summary>The full path of a process's program, or null (protected processes do not say).</summary>
        public static string PathOf(int pid)
        {
            IntPtr h = OpenProcess(QueryLimitedInformation, false, pid);
            if (h == IntPtr.Zero) return null;
            try
            {
                var sb = new StringBuilder(1024);
                int size = sb.Capacity;
                return QueryFullProcessImageNameW(h, 0, sb, ref size) ? sb.ToString() : null;
            }
            finally { CloseHandle(h); }
        }
    }

    /// <summary>
    /// Takes one reading of the whole PC: every process (grouped into apps), processor and memory totals, each card's load, and NVIDIA cards'
    /// power. One instance keeps the previous read, so the second and later reads have processor shares. Not thread-safe.
    /// </summary>
    public sealed class ResourceSampler : IDisposable
    {
        ProcSnapshot prev;
        GpuCounters gpu;
        bool gpuTried;
        readonly AppNames names = new AppNames();
        readonly AdapterTotals network = new AdapterTotals();
        Dictionary<string, string> adapters;
        DateTime adaptersRead = DateTime.MinValue;
        readonly int cpus = Environment.ProcessorCount;

        /// <param name="gpus">Card readings to use (the recorder averages them over its interval); null reads NVIDIA's cards now.</param>
        public ResourceSample Sample(List<GpuReading> gpus = null)
        {
            if (!gpuTried) { gpuTried = true; gpu = GpuCounters.TryOpen(); }
            if (adapters == null || DateTime.Now - adaptersRead > TimeSpan.FromMinutes(10)) { adapters = GpuAdapters.Read(); adaptersRead = DateTime.Now; }

            ProcSnapshot cur = ProcReader.Read();
            NetCounters.Fill(cur);
            List<KeyValuePair<string, double>> engineItems = null, memoryItems = null;
            if (gpu != null) try { gpu.Read(out engineItems, out memoryItems); } catch (Exception) { }
            engineItems = engineItems ?? new List<KeyValuePair<string, double>>();
            memoryItems = memoryItems ?? new List<KeyValuePair<string, double>>();

            var s = new ResourceSample { Time = cur.Time, HasCpu = prev != null };
            // After sleep or a long stall the shares would be averaged over the gap: start again instead.
            if (prev != null && (cur.Clock - prev.Clock) / (double)Stopwatch.Frequency > 30) { prev = null; s.HasCpu = false; }
            s.HasNet = NetCounters.Supported;
            double down, up;
            network.Read(out down, out up);
            if (s.HasCpu) { s.NetDown = down; s.NetUp = up; }
            s.Cpu = ResourceNames.TotalCpu(prev, cur, cpus);
            long used, total;
            ProcReader.Memory(out used, out total);
            s.MemUsedMb = used; s.MemTotalMb = total;
            s.Apps = ResourceNames.Group(prev, cur, cpus, GpuCounters.ByPid(engineItems), GpuCounters.MemoryByPid(memoryItems), adapters, names.Of);

            // Cards: NVIDIA's with power; other hardware adapters with their load from the counters.
            s.Gpus = gpus ?? Nvml.Read();
            var byAdapter = GpuCounters.ByAdapter(engineItems);
            var nvidiaNames = s.Gpus.Select(g => g.Name).ToList();
            foreach (var a in adapters)
            {
                if (nvidiaNames.Remove(a.Value)) continue;
                if (a.Value.IndexOf("NVIDIA", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                double load;
                s.Gpus.Add(new GpuReading { Name = a.Value, Util = byAdapter.TryGetValue(a.Key, out load) ? load : 0 });
            }
            prev = cur;
            return s;
        }

        public void Dispose() { if (gpu != null) gpu.Dispose(); }
    }

    /// <summary>"What's slowing my PC": plain-English findings about one reading (pure; unit-tested).</summary>
    public static class ResourceAdvice
    {
        public sealed class Finding { public string Kind = "info", Text = ""; }   // good, info, warn, bad

        static string Procs(AppUse a) { return a.Processes > 1 ? " (" + a.Processes.ToString("N0", CultureInfo.CurrentCulture) + " processes)" : ""; }

        public static List<Finding> Now(ResourceSample s)
        {
            var list = new List<Finding>();
            if (s == null) return list;
            var byCpu = s.Apps.OrderByDescending(a => a.Cpu).ToList();
            if (s.HasCpu && s.Cpu >= 60)
            {
                var top = byCpu.FirstOrDefault();
                string who = top != null && top.Cpu >= 5 ? " " + top.Name + " uses " + ResourceTimeline.Pct(top.Cpu) + " of it" + Procs(top) + "." : " No single app stands out: many small ones add up.";
                list.Add(new Finding { Kind = s.Cpu >= 85 ? "bad" : "warn", Text = (s.Cpu >= 85 ? "The processor is nearly fully busy (" : "The processor is busy (") + ResourceTimeline.Pct(s.Cpu) + ")." + who });
            }
            if (s.MemTotalMb > 0)
            {
                double share = 100.0 * s.MemUsedMb / s.MemTotalMb;
                if (share >= 80)
                {
                    var top = s.Apps.OrderByDescending(a => a.Memory).FirstOrDefault();
                    list.Add(new Finding
                    {
                        Kind = share >= 90 ? "bad" : "warn",
                        Text = (share >= 90 ? "Memory is nearly full: " : "Memory is getting full: ") + ResourceTimeline.Gb(s.MemUsedMb) + " of " + ResourceTimeline.Gb(s.MemTotalMb) + " in use."
                            + (top != null ? " " + top.Name + " holds " + ResourceTimeline.Gb(top.Memory >> 20) + Procs(top) + "." : ""),
                    });
                }
            }
            foreach (var g in s.Gpus)
            {
                bool atLimit = !double.IsNaN(g.Watts) && !double.IsNaN(g.LimitW) && g.LimitW > 0 && g.Watts >= 0.93 * g.LimitW;
                if (double.IsNaN(g.Util) || (g.Util < 85 && !atLimit)) continue;
                string card = g.Short;
                var user = s.Apps.Where(a => a.Gpu >= 20 && string.Equals(a.GpuCard, card, StringComparison.OrdinalIgnoreCase)).OrderByDescending(a => a.Gpu).FirstOrDefault()
                    ?? s.Apps.Where(a => a.Gpu >= 20).OrderByDescending(a => a.Gpu).FirstOrDefault();
                string text = "The " + card + " is " + (g.Util >= 85 ? "fully busy (" + ResourceTimeline.Pct(g.Util) + ")" : "busy");
                if (!double.IsNaN(g.Watts)) text += ", drawing " + ResourceTimeline.W(g.Watts) + (atLimit ? ", at its power limit of " + ResourceTimeline.W(g.LimitW) : "");
                text += "." + (user != null ? " " + user.Name + " is using it." : "");
                list.Add(new Finding { Kind = "info", Text = text });
            }
            foreach (var a in s.Apps.Where(a => a.Processes >= 100).OrderByDescending(a => a.Processes).Take(2))
                list.Add(new Finding { Kind = "info", Text = a.Name + " runs " + a.Processes.ToString("N0", CultureInfo.CurrentCulture) + " processes. Browsers start one for each tab, so closing tabs frees processor and memory." });
            if (list.Count == 0 && s.HasCpu) list.Add(new Finding { Kind = "good", Text = "Nothing is straining this PC right now." });
            return list;
        }
    }

    /// <summary>Ends processes the user chose on the live view (never Windows' own; never a reused pid).</summary>
    public static class ProcessEnder
    {
        /// <summary>Ends each process that still is the one that was listed (same start time). Returns how many ended and the first problem.</summary>
        public static int End(IEnumerable<ProcUse> procs, out string problem)
        {
            problem = null;
            int ended = 0, self = Process.GetCurrentProcess().Id;
            foreach (var p in procs)
            {
                if (p.Pid == self || p.Pid <= 4) continue;
                try
                {
                    using (var proc = Process.GetProcessById(p.Pid))
                    {
                        long started;
                        try { started = proc.StartTime.ToUniversalTime().ToFileTimeUtc(); }
                        catch (Exception) { started = p.CreateTime; }   // protected processes hide their start time; the kill is refused anyway
                        if (p.CreateTime != 0 && Math.Abs(started - p.CreateTime) > 10000000) continue;   // the pid now belongs to another process
                        proc.Kill();
                        ended++;
                    }
                }
                catch (ArgumentException) { ended++; }    // already gone
                catch (Exception ex) { if (problem == null) problem = ex is System.ComponentModel.Win32Exception ? "Windows refused (" + ex.Message.TrimEnd('.') + "). Running Tweak Bench as administrator can end more." : ex.Message; }
            }
            return ended;
        }
    }
}
