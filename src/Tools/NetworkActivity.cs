using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Web.Script.Serialization;

namespace TweakBench.Tools
{
    /// <summary>One app's network activity in a sample or a minute: connections it had open and new ones it made.</summary>
    public sealed class AppActivity
    {
        public string Name = "";
        /// <summary>Open connections (TCP connections plus UDP sockets) at the busiest moment.</summary>
        public int Open;
        /// <summary>New connections made in the period.</summary>
        public int New;
    }

    /// <summary>
    /// Five seconds of network activity: total download/upload on the active adapter, and per app how many connections were open and
    /// how many new ones were made. Windows gives per-app connection lists without administrator rights; per-app byte counts it does not
    /// (that needs an administrator-only kernel trace), so traffic is the adapter total.
    /// </summary>
    public sealed class ActivitySample
    {
        public string TimeText = "";
        public double Seconds = 5;
        public double RxBps, TxBps;
        public int Open, New;
        public List<AppActivity> Apps = new List<AppActivity>();

        [ScriptIgnore] public DateTime Time { get { return NetMonitorLog.ParseTime(TimeText); } set { TimeText = NetMonitorLog.Stamp(value); } }
    }

    /// <summary>What happened on the network just before a drop, kept with the drop.</summary>
    public sealed class DropActivity
    {
        /// <summary>New connections in the 2 minutes before, and typically in 2 minutes over the hour before (-1 = not enough history).</summary>
        public int NewBefore, TypicalNew = -1;
        /// <summary>Average download/upload in the 30 seconds before (bytes per second), and typically over the hour before (-1 = unknown).</summary>
        public double RxBefore, TxBefore, TypicalRx = -1;
        /// <summary>The busiest apps in the 2 minutes before, most new connections first.</summary>
        public List<AppActivity> TopApps = new List<AppActivity>();
        /// <summary>Activity was far above normal just before the drop.</summary>
        public bool Spike;
        /// <summary>"connections", "download", "upload" or "" (what spiked).</summary>
        public string SpikeKind = "";
        /// <summary>The 5-second samples from 3 minutes before until the end, for the drop's chart.</summary>
        public List<ActivitySample> Timeline = new List<ActivitySample>();
    }

    /// <summary>Takes activity samples (call <see cref="Sample"/> every few seconds from one thread). Read-only.</summary>
    public sealed class ActivityTracker
    {
        HashSet<string> previous;
        readonly Dictionary<int, string> names = new Dictionary<int, string>();
        DateTime lastNames = DateTime.MinValue, lastTime = DateTime.MinValue;
        string lastAdapter;
        long lastRx = -1, lastTx = -1;

        public ActivitySample Sample(DateTime now, string adapterId)
        {
            var s = new ActivitySample { Time = now };
            // Traffic: the adapter's byte counters since the last sample.
            long rx = -1, tx = -1;
            try
            {
                var n = adapterId == null ? null : NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(x => x.Id == adapterId);
                if (n != null) { var st = n.GetIPStatistics(); rx = st.BytesReceived; tx = st.BytesSent; }
            }
            catch (Exception) { }
            double seconds = lastTime == DateTime.MinValue ? 0 : (now - lastTime).TotalSeconds;
            if (seconds > 0 && adapterId == lastAdapter && rx >= lastRx && tx >= lastTx && lastRx >= 0)
            {
                s.Seconds = seconds;
                s.RxBps = (rx - lastRx) / seconds;
                s.TxBps = (tx - lastTx) / seconds;
            }
            lastRx = rx; lastTx = tx; lastTime = now; lastAdapter = adapterId;

            // Connections per process.
            var conns = Connections.Read();
            if ((now - lastNames).TotalSeconds > 60 || conns.Any(c => !names.ContainsKey(c.Pid))) RefreshNames(now);
            var keys = new HashSet<string>(conns.Select(c => c.Key));
            var byApp = new Dictionary<string, AppActivity>(StringComparer.OrdinalIgnoreCase);
            foreach (var c in conns)
            {
                string name;
                if (!names.TryGetValue(c.Pid, out name)) name = c.Pid == 4 ? "Windows (System)" : "Unknown";
                AppActivity a;
                if (!byApp.TryGetValue(name, out a)) byApp[name] = a = new AppActivity { Name = name };
                a.Open++;
                if (previous != null && !previous.Contains(c.Key)) a.New++;
            }
            previous = keys;
            s.Open = byApp.Values.Sum(a => a.Open);
            s.New = byApp.Values.Sum(a => a.New);
            s.Apps = byApp.Values.OrderByDescending(a => a.New).ThenByDescending(a => a.Open).Take(8).ToList();
            return s;
        }

        void RefreshNames(DateTime now)
        {
            lastNames = now;
            names.Clear();
            foreach (var p in Process.GetProcesses())
                using (p)
                {
                    try { names[p.Id] = NetActivity.FriendlyName(p.ProcessName); } catch (Exception) { }
                }
        }
    }

    /// <summary>Reads the TCP connections and UDP sockets of every process (GetExtendedTcpTable / GetExtendedUdpTable; no administrator rights).</summary>
    public static class Connections
    {
        public sealed class Conn { public int Pid; public string Key = ""; }

        [DllImport("iphlpapi.dll")] static extern int GetExtendedTcpTable(IntPtr table, ref int size, bool order, int af, int tableClass, int reserved);
        [DllImport("iphlpapi.dll")] static extern int GetExtendedUdpTable(IntPtr table, ref int size, bool order, int af, int tableClass, int reserved);

        const int AfInet = 2, AfInet6 = 23, TcpOwnerPidAll = 5, UdpOwnerPid = 1, StateListen = 2;

        public static List<Conn> Read()
        {
            var list = new List<Conn>();
            Tcp(list, AfInet, 24);
            Tcp(list, AfInet6, 56);
            Udp(list, AfInet, 12);
            Udp(list, AfInet6, 28);
            return list;
        }

        static IntPtr Table(bool tcp, int af, int cls)
        {
            int size = 0;
            for (int attempt = 0; attempt < 4; attempt++)
            {
                if (tcp) GetExtendedTcpTable(IntPtr.Zero, ref size, false, af, cls, 0); else GetExtendedUdpTable(IntPtr.Zero, ref size, false, af, cls, 0);
                if (size <= 0) return IntPtr.Zero;
                size += 4096;   // room for connections made meanwhile
                IntPtr buffer = Marshal.AllocHGlobal(size);
                int rc = tcp ? GetExtendedTcpTable(buffer, ref size, false, af, cls, 0) : GetExtendedUdpTable(buffer, ref size, false, af, cls, 0);
                if (rc == 0) return buffer;
                Marshal.FreeHGlobal(buffer);
                if (rc != 122) return IntPtr.Zero;   // 122: still too small, try again
            }
            return IntPtr.Zero;
        }

        static void Tcp(List<Conn> into, int af, int rowSize)
        {
            IntPtr t = IntPtr.Zero;
            try
            {
                t = Table(true, af, TcpOwnerPidAll);
                if (t == IntPtr.Zero) return;
                int count = Marshal.ReadInt32(t);
                for (int i = 0; i < count; i++)
                {
                    IntPtr r = t + 4 + i * rowSize;
                    int state, pid;
                    string key;
                    if (af == AfInet)
                    {
                        state = Marshal.ReadInt32(r);
                        uint remote = (uint)Marshal.ReadInt32(r + 12);
                        if ((remote & 0xFF) == 127 || remote == 0) continue;     // loopback or unconnected
                        pid = Marshal.ReadInt32(r + 20);
                        key = "t4|" + pid + "|" + (uint)Marshal.ReadInt32(r + 4) + ":" + Marshal.ReadInt32(r + 8) + "|" + remote + ":" + Marshal.ReadInt32(r + 16);
                    }
                    else
                    {
                        var remote = new byte[16];
                        Marshal.Copy(r + 24, remote, 0, 16);
                        if (IsLoopbackOrZero6(remote)) continue;
                        state = Marshal.ReadInt32(r + 48);
                        pid = Marshal.ReadInt32(r + 52);
                        var local = new byte[16];
                        Marshal.Copy(r, local, 0, 16);
                        key = "t6|" + pid + "|" + BitConverter.ToString(local) + ":" + Marshal.ReadInt32(r + 20) + "|" + BitConverter.ToString(remote) + ":" + Marshal.ReadInt32(r + 44);
                    }
                    // Listening sockets are not traffic, and process 0 owns connections that are already closing (TIME_WAIT):
                    // counting those would show "Idle" as a busy app and count each closing connection as a new one.
                    if (state == StateListen || pid == 0) continue;
                    into.Add(new Conn { Pid = pid, Key = key });
                }
            }
            catch (Exception) { }
            finally { if (t != IntPtr.Zero) Marshal.FreeHGlobal(t); }
        }

        /// <summary>UDP sockets have no remote end in this table; browsers use one per QUIC (HTTP/3) connection, so they count as connections.</summary>
        static void Udp(List<Conn> into, int af, int rowSize)
        {
            IntPtr t = IntPtr.Zero;
            try
            {
                t = Table(false, af, UdpOwnerPid);
                if (t == IntPtr.Zero) return;
                int count = Marshal.ReadInt32(t);
                for (int i = 0; i < count; i++)
                {
                    IntPtr r = t + 4 + i * rowSize;
                    int pid, port;
                    string addr;
                    if (af == AfInet)
                    {
                        uint local = (uint)Marshal.ReadInt32(r);
                        if ((local & 0xFF) == 127) continue;
                        addr = local.ToString(CultureInfo.InvariantCulture);
                        port = Marshal.ReadInt32(r + 4);
                        pid = Marshal.ReadInt32(r + 8);
                    }
                    else
                    {
                        var local = new byte[16];
                        Marshal.Copy(r, local, 0, 16);
                        if (IsLoopback6(local)) continue;
                        addr = BitConverter.ToString(local);
                        port = Marshal.ReadInt32(r + 20);
                        pid = Marshal.ReadInt32(r + 24);
                    }
                    if (pid == 0) continue;
                    into.Add(new Conn { Pid = pid, Key = "u" + af + "|" + pid + "|" + addr + ":" + port });
                }
            }
            catch (Exception) { }
            finally { if (t != IntPtr.Zero) Marshal.FreeHGlobal(t); }
        }

        static bool IsLoopback6(byte[] a) { for (int i = 0; i < 15; i++) if (a[i] != 0) return false; return a[15] == 1; }
        static bool IsLoopbackOrZero6(byte[] a) { for (int i = 0; i < 15; i++) if (a[i] != 0) return false; return a[15] <= 1; }
    }

    /// <summary>Pure helpers: minute summaries, what happened before a drop, and which apps keep showing up before drops (unit-tested).</summary>
    public static class NetActivity
    {
        public const int BeforeSeconds = 120, TimelineBeforeSeconds = 180;

        static readonly Dictionary<string, string> Known = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "chrome", "Chrome" }, { "msedge", "Edge" }, { "firefox", "Firefox" }, { "brave", "Brave" }, { "opera", "Opera" }, { "vivaldi", "Vivaldi" },
            { "jancy", "Jancy" }, { "steam", "Steam" }, { "steamwebhelper", "Steam" }, { "EpicGamesLauncher", "Epic Games" }, { "Discord", "Discord" },
            { "OneDrive", "OneDrive" }, { "Dropbox", "Dropbox" }, { "svchost", "Windows services" }, { "System", "Windows (System)" },
            { "Teams", "Teams" }, { "ms-teams", "Teams" }, { "Zoom", "Zoom" }, { "qbittorrent", "qBittorrent" }, { "MsMpEng", "Microsoft Defender" },
            { "explorer", "File Explorer" }, { "Spotify", "Spotify" }, { "Battle.net", "Battle.net" },
        };

        /// <summary>"msedge" -> "Edge"; unknown names keep their own spelling. Helper processes of one app are named alike, so they add up.</summary>
        public static string FriendlyName(string processName)
        {
            string n = processName ?? "";
            string known;
            return Known.TryGetValue(n, out known) ? known : n;
        }

        public static bool IsBrowser(string name)
        {
            return new[] { "Chrome", "Edge", "Firefox", "Brave", "Opera", "Vivaldi", "Jancy" }.Contains(name, StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>Adds up samples into per-app totals: new connections summed, open connections at their highest.</summary>
        public static List<AppActivity> Combine(IEnumerable<ActivitySample> samples, int top)
        {
            var by = new Dictionary<string, AppActivity>(StringComparer.OrdinalIgnoreCase);
            foreach (var s in samples)
                foreach (var a in s.Apps)
                {
                    AppActivity t;
                    if (!by.TryGetValue(a.Name, out t)) by[a.Name] = t = new AppActivity { Name = a.Name };
                    t.New += a.New;
                    t.Open = Math.Max(t.Open, a.Open);
                }
            return by.Values.Where(a => a.New > 0 || a.Open > 0).OrderByDescending(a => a.New).ThenByDescending(a => a.Open).Take(top).ToList();
        }

        /// <summary>Adds a minute's activity (traffic, new connections, busiest apps) to its monitoring minute.</summary>
        public static void FillMinute(NetMinute m, IEnumerable<ActivitySample> all)
        {
            DateTime start = m.Time, end = start.AddMinutes(1);
            var samples = all.Where(s => s.Time >= start && s.Time < end).ToList();
            if (samples.Count == 0) return;
            m.RxBytes = (long)samples.Sum(s => s.RxBps * s.Seconds);
            m.TxBytes = (long)samples.Sum(s => s.TxBps * s.Seconds);
            m.PeakRxBps = samples.Max(s => s.RxBps);
            m.NewConns = samples.Sum(s => s.New);
            m.OpenMax = samples.Max(s => s.Open);
            m.Apps = Combine(samples, 6);
        }

        /// <summary>
        /// What happened before a drop. A spike is at least 150 new connections in the 2 minutes before and 4x the usual for 2 minutes,
        /// or a download or upload of at least 1 MB/s in the 30 seconds before and 4x the usual rate.
        /// </summary>
        public static DropActivity Before(DateTime start, DateTime end, List<ActivitySample> history)
        {
            var a = new DropActivity();
            var before = history.Where(s => s.Time >= start.AddSeconds(-BeforeSeconds) && s.Time < start).ToList();
            var last30 = before.Where(s => s.Time >= start.AddSeconds(-30)).ToList();
            a.NewBefore = before.Sum(s => s.New);
            a.RxBefore = last30.Count == 0 ? 0 : last30.Average(s => s.RxBps);
            a.TxBefore = last30.Count == 0 ? 0 : last30.Average(s => s.TxBps);
            a.TopApps = Combine(before, 5);
            a.Timeline = history.Where(s => s.Time >= start.AddSeconds(-TimelineBeforeSeconds) && s.Time <= end.AddSeconds(30)).ToList();

            // The usual level: 2-minute windows over the hour before, ending before the 2 minutes that are judged.
            var earlier = history.Where(s => s.Time >= start.AddMinutes(-60) && s.Time < start.AddSeconds(-BeforeSeconds)).ToList();
            if (earlier.Count >= 24)   // at least 2 minutes of 5-second samples
            {
                var windows = earlier.GroupBy(s => (long)((start - s.Time).TotalSeconds / BeforeSeconds)).Select(g => (double)g.Sum(s => s.New)).ToList();
                a.TypicalNew = (int)Math.Round(NetProbe.Percentile(windows, 50));
                a.TypicalRx = NetProbe.Percentile(earlier.Select(s => s.RxBps).ToList(), 50);
                double typicalTx = NetProbe.Percentile(earlier.Select(s => s.TxBps).ToList(), 50);
                if (a.NewBefore >= 150 && a.NewBefore >= 4 * Math.Max(a.TypicalNew, 1)) { a.Spike = true; a.SpikeKind = "connections"; }
                else if (a.RxBefore >= 1e6 && a.RxBefore >= 4 * Math.Max(a.TypicalRx, 1)) { a.Spike = true; a.SpikeKind = "download"; }
                else if (a.TxBefore >= 1e6 && a.TxBefore >= 4 * Math.Max(typicalTx, 1)) { a.Spike = true; a.SpikeKind = "upload"; }
            }
            else if (a.NewBefore >= 300) { a.Spike = true; a.SpikeKind = "connections"; }
            return a;
        }

        public static string Rate(double bytesPerSecond)
        {
            double mbps = bytesPerSecond * 8 / 1e6;
            return mbps >= 10 ? mbps.ToString("0", CultureInfo.InvariantCulture) + " Mbps" : mbps.ToString("0.#", CultureInfo.InvariantCulture) + " Mbps";
        }

        /// <summary>"after heavy activity: Jancy made 412 new connections in the 2 minutes before (usually about 20)".</summary>
        public static string Describe(DropActivity a)
        {
            if (a == null) return "";
            var top = a.TopApps.FirstOrDefault();
            if (a.Spike && a.SpikeKind == "connections" && top != null)
                return "after heavy activity: " + top.Name + " made " + top.New + " new connections in the 2 minutes before (" + a.NewBefore + " in all" + (a.TypicalNew >= 0 ? ", usually about " + a.TypicalNew : "") + ")";
            if (a.Spike && a.SpikeKind == "download") return "after heavy downloading: " + Rate(a.RxBefore) + " in the 30 seconds before" + (a.TypicalRx >= 0 ? " (usually " + Rate(a.TypicalRx) + ")" : "") + (top != null ? "; busiest app " + top.Name : "");
            if (a.Spike && a.SpikeKind == "upload") return "after heavy uploading: " + Rate(a.TxBefore) + " in the 30 seconds before" + (top != null ? "; busiest app " + top.Name : "");
            return "";
        }

        /// <summary>Apps that were the busiest before at least two drops that followed a spike, with how many.</summary>
        public static List<Tuple<string, int>> Suspects(List<NetDrop> drops)
        {
            return drops.Where(d => d.Activity != null && d.Activity.Spike && d.Activity.TopApps.Count > 0)
                .GroupBy(d => d.Activity.TopApps[0].Name, StringComparer.OrdinalIgnoreCase)
                .Select(g => Tuple.Create(g.Key, g.Count())).Where(t => t.Item2 >= 2).OrderByDescending(t => t.Item2).ToList();
        }

        /// <summary>Sample activity for screenshots and tests: a quiet hour, then a browser opening hundreds of connections just before <paramref name="spikeAt"/>.</summary>
        public static List<ActivitySample> SampleHistory(DateTime spikeAt, string app = "Jancy", DateTime? until = null)
        {
            var list = new List<ActivitySample>();
            var rnd = new Random(7);
            for (DateTime t = spikeAt.AddMinutes(-65); t < (until ?? spikeAt.AddMinutes(3)); t = t.AddSeconds(5))
            {
                bool spike = t >= spikeAt.AddSeconds(-90) && t < spikeAt;
                int browserNew = spike ? 25 + rnd.Next(20) : rnd.Next(2);
                var s = new ActivitySample { Time = t, Seconds = 5, RxBps = spike ? 6e6 + rnd.Next(2000000) : 1.5e5 + rnd.Next(100000), TxBps = 3e4 + rnd.Next(20000) };
                s.Apps.Add(new AppActivity { Name = app, New = browserNew, Open = spike ? 300 : 40 });
                s.Apps.Add(new AppActivity { Name = "Steam", New = rnd.Next(2), Open = 12 });
                s.Apps.Add(new AppActivity { Name = "Discord", New = rnd.Next(2), Open = 8 });
                s.Apps.Add(new AppActivity { Name = "Windows services", New = rnd.Next(3), Open = 20 });
                s.New = s.Apps.Sum(a => a.New);
                s.Open = s.Apps.Sum(a => a.Open);
                list.Add(s);
            }
            return list;
        }
    }
}

namespace TweakBench.Tools
{
    /// <summary>One bar of the activity chart: average traffic and new connections per app over a stretch of time.</summary>
    public sealed class ChartBucket
    {
        public DateTime Start, End;
        public double RxBps, TxBps;
        public int New;
        /// <summary>Short blips (1-2 second losses) in the bar; only from monitor minutes.</summary>
        public int Blips;
        public Dictionary<string, int> NewByApp = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        /// <summary>False where the monitor was not running (no data): drawn as a gap.</summary>
        public bool HasData;
    }

    /// <summary>Turns monitor minutes or 5-second samples into chart bars (pure; unit-tested).</summary>
    public static class ChartData
    {
        /// <summary>Splits [from, to) into at most <paramref name="maxBuckets"/> bars of whole minutes and adds the minutes into them.</summary>
        public static List<ChartBucket> FromMinutes(List<NetMinute> minutes, DateTime from, DateTime to, int maxBuckets)
        {
            double totalMinutes = Math.Max(1, (to - from).TotalMinutes);
            int per = Math.Max(1, (int)Math.Ceiling(totalMinutes / Math.Max(1, maxBuckets)));
            var list = new List<ChartBucket>();
            DateTime start = new DateTime(from.Year, from.Month, from.Day, from.Hour, from.Minute, 0, from.Kind);
            for (DateTime t = start; t < to; t = t.AddMinutes(per)) list.Add(new ChartBucket { Start = t, End = t.AddMinutes(per) });
            if (list.Count == 0) return list;
            foreach (var m in minutes)
            {
                int i = (int)Math.Floor((m.Time - start).TotalMinutes / per);
                if (i < 0 || i >= list.Count) continue;
                var b = list[i];
                b.HasData = true;
                b.RxBps += m.RxBytes / 60.0 / per;
                b.TxBps += m.TxBytes / 60.0 / per;
                b.New += m.NewConns;
                b.Blips += m.Blips;
                foreach (var a in m.Apps ?? new List<AppActivity>()) Add(b, a.Name, a.New);
            }
            return list;
        }

        public static List<ChartBucket> FromSamples(List<ActivitySample> samples)
        {
            return samples.OrderBy(s => s.Time).Select(s =>
            {
                var b = new ChartBucket { Start = s.Time.AddSeconds(-s.Seconds), End = s.Time, RxBps = s.RxBps, TxBps = s.TxBps, New = s.New, HasData = true };
                foreach (var a in s.Apps) Add(b, a.Name, a.New);
                return b;
            }).ToList();
        }

        static void Add(ChartBucket b, string name, int n)
        {
            if (n <= 0) return;
            int have;
            b.NewByApp.TryGetValue(name, out have);
            b.NewByApp[name] = have + n;
        }

        /// <summary>The apps with the most new connections across all bars, at most <paramref name="max"/>: they get their own colour, the rest is "Other".</summary>
        public static List<string> TopApps(List<ChartBucket> buckets, int max)
        {
            return buckets.SelectMany(b => b.NewByApp).GroupBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase)
                .Select(g => new { Name = g.Key, Total = g.Sum(kv => kv.Value) }).Where(x => x.Total > 0)
                .OrderByDescending(x => x.Total).ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase).Take(max).Select(x => x.Name).ToList();
        }

        /// <summary>Monitor minutes made from samples (for the demo and tests).</summary>
        public static List<NetMinute> MinutesFromSamples(List<ActivitySample> samples)
        {
            var list = new List<NetMinute>();
            foreach (var g in samples.GroupBy(s => new DateTime(s.Time.Year, s.Time.Month, s.Time.Day, s.Time.Hour, s.Time.Minute, 0)))
            {
                var m = new NetMinute { Time = g.Key, Samples = 60, InternetOk = 60 };
                NetActivity.FillMinute(m, g);
                list.Add(m);
            }
            return list;
        }
    }
}
