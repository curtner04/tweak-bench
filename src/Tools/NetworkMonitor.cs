using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using Microsoft.Win32;
using TweakBench.Core;

namespace TweakBench.Tools
{
    /// <summary>One second of monitoring: what the adapter, the router, the internet and DNS did.</summary>
    public sealed class NetSample
    {
        public DateTime Time;
        /// <summary>A network adapter is connected (Windows has a route to the internet).</summary>
        public bool AdapterUp = true;
        public bool Wireless;
        /// <summary>For Wi-Fi: the adapter reports a Wi-Fi connection (false = Wi-Fi disconnected).</summary>
        public bool WifiConnected = true;
        /// <summary>Wi-Fi signal in dBm (0 = unknown).</summary>
        public int Signal;
        public string Bssid = "";
        /// <summary>A router (gateway) was pinged this second.</summary>
        public bool RouterTested;
        /// <summary>Router answer time; NaN = no answer.</summary>
        public double RouterMs = double.NaN;
        /// <summary>The faster answer of 1.1.1.1 and 8.8.8.8; NaN = neither answered.</summary>
        public double InternetMs = double.NaN;
        /// <summary>DNS test result; null = not tested this second.</summary>
        public bool? DnsOk;
    }

    /// <summary>A drop, slow spell or DNS failure the monitor recorded. Times are stored as ISO strings so the file reads the same in any time zone.</summary>
    public sealed class NetDrop
    {
        public const string KindDrop = "drop", KindSlow = "slow", KindDns = "dns";
        public const string CausePc = "pc", CauseWifiLink = "wifi-link", CauseRouter = "router", CauseProvider = "provider", CauseBeyond = "beyond-router",
            CauseDns = "dns", CauseLocalSlow = "local-slow", CauseUpstreamSlow = "upstream-slow";

        public string Kind = KindDrop;
        public string StartText = "", EndText = "";
        public double Seconds;
        public string Cause = "";
        public bool Wireless;
        public string Adapter = "", Ssid = "";
        /// <summary>Wi-Fi signal (dBm) just before it started; 0 = unknown.</summary>
        public int SignalBefore;
        /// <summary>The PC came back on a different access point (or band) than before.</summary>
        public bool Roamed;
        /// <summary>For slow spells: the slowest internet answer (ms).</summary>
        public double WorstMs;
        public string Note = "";
        /// <summary>Network activity just before (connections per app, traffic); null when it was not recorded.</summary>
        public DropActivity Activity;

        [ScriptIgnore] public DateTime Start { get { return NetMonitorLog.ParseTime(StartText); } set { StartText = NetMonitorLog.Stamp(value); } }
        [ScriptIgnore] public DateTime End { get { return NetMonitorLog.ParseTime(EndText); } set { EndText = NetMonitorLog.Stamp(value); } }
    }

    /// <summary>A minute of monitoring, for uptime and latency statistics.</summary>
    public sealed class NetMinute
    {
        public string TimeText = "";
        public int Samples, InternetOk, RouterTested, RouterOk, Blips;
        /// <summary>Seconds lost in blips, and blips in which the router did not answer either (from 1.6.0; 0 in older logs).</summary>
        public int BlipSeconds, BlipsLocal;
        public double InternetAvg, InternetMax, RouterAvg;
        /// <summary>Average Wi-Fi signal (dBm); 0 = not Wi-Fi or unknown.</summary>
        public int Signal;
        /// <summary>Traffic on the adapter (bytes) and the fastest 5 seconds of download (bytes per second).</summary>
        public long RxBytes, TxBytes;
        public double PeakRxBps;
        /// <summary>New connections made in the minute, the most open at once, and the busiest apps.</summary>
        public int NewConns, OpenMax;
        public List<AppActivity> Apps = new List<AppActivity>();

        [ScriptIgnore] public DateTime Time { get { return NetMonitorLog.ParseTime(TimeText); } set { TimeText = NetMonitorLog.Stamp(value); } }
    }

    /// <summary>
    /// Turns one-second samples into drops, slow spells and DNS failures, and works out where each one happened (pure; unit-tested).
    /// A drop starts after 3 seconds without any internet answer and ends after 2 good seconds; 1-2 second losses count as blips.
    /// A gap of more than 15 seconds between samples (sleep, a paused PC) ends anything open and is never counted as a drop.
    /// </summary>
    public sealed class DropDetector
    {
        public const int FailToStart = 3, OkToEnd = 2, SlowToStart = 5, DnsFailToStart = 2;
        public static readonly TimeSpan GapLimit = TimeSpan.FromSeconds(15), Grace = TimeSpan.FromSeconds(45);

        public readonly List<NetDrop> Finished = new List<NetDrop>();
        public readonly List<NetMinute> FinishedMinutes = new List<NetMinute>();

        NetSample last, beforeTrouble;
        DateTime graceUntil = DateTime.MinValue;
        bool routerEverAnswered;
        readonly List<double> internetBase = new List<double>(), routerBase = new List<double>();

        // the open drop
        NetDrop drop;
        readonly List<NetSample> dropSamples = new List<NetSample>();
        int failRun, okRun;
        DateTime failStart, okStart;
        // the open slow spell
        NetDrop slow;
        int slowRun, normalRun;
        DateTime slowStart, normalStart;
        readonly List<NetSample> slowSamples = new List<NetSample>();
        // the open DNS failure
        NetDrop dns;
        int dnsFailRun;
        DateTime dnsFailStart;
        // the minute being collected
        NetMinute minute;
        double minuteInternetSum, minuteRouterSum, minuteSignalSum;
        int minuteSignalCount, minuteFailRun, runRouterTested, runRouterOk;

        public string State
        {
            get
            {
                if (last != null && !last.AdapterUp) return "no-network";
                if (drop != null) return "drop";
                if (dns != null) return "dns";
                if (slow != null) return "slow";
                return "online";
            }
        }

        /// <summary>When the current state began (the open drop, slow spell or DNS failure), or null when online.</summary>
        public DateTime? Since { get { return drop != null ? drop.Start : dns != null ? dns.Start : slow != null ? slow.Start : (DateTime?)null; } }

        /// <summary>Typical internet answer time over the last few minutes (NaN until 30 answers are in).</summary>
        public double Baseline { get { return internetBase.Count < 30 ? double.NaN : NetProbe.Percentile(internetBase, 50); } }
        double RouterBaseline { get { return routerBase.Count < 30 ? double.NaN : NetProbe.Percentile(routerBase, 50); } }

        /// <summary>The PC switched to another adapter: whether the router answers pings must be learnt again.</summary>
        public void AdapterChanged() { routerEverAnswered = false; routerBase.Clear(); }

        /// <summary>Starts a quiet period (the monitor just started, or the PC woke up) in which reconnecting is not counted as a drop.</summary>
        public void StartGrace(DateTime now) { graceUntil = now + Grace; }

        public void Feed(NetSample s)
        {
            if (last != null && s.Time - last.Time > GapLimit)
            {
                // Asleep or paused: close what was open at the last sample, and do not count the reconnect after waking.
                CloseAll(last.Time, "ended when the PC went to sleep or stopped");
                FlushMinute();
                graceUntil = s.Time + Grace;
            }
            Minute(s);

            if (!double.IsNaN(s.RouterMs)) { routerEverAnswered = true; Keep(routerBase, s.RouterMs); }
            bool internetOk = !double.IsNaN(s.InternetMs);
            bool inGrace = s.Time < graceUntil;

            // ---- drops
            if (!internetOk)
            {
                if (failRun == 0) { failStart = s.Time; if (drop == null) beforeTrouble = last; }
                failRun++;
                okRun = 0;
                if (drop == null && failRun >= FailToStart && !inGrace)
                {
                    EndSlow(s.Time);
                    EndDns(s.Time);
                    drop = new NetDrop { Kind = NetDrop.KindDrop, Start = failStart, Wireless = s.Wireless };
                    if (beforeTrouble != null && beforeTrouble.Wireless) { drop.SignalBefore = beforeTrouble.Signal; drop.Wireless = true; }
                    dropSamples.Clear();
                }
                if (drop != null) dropSamples.Add(s);
            }
            else
            {
                if (okRun == 0) okStart = s.Time;
                okRun++;
                failRun = 0;
                if (drop != null)
                {
                    dropSamples.Add(s);
                    if (okRun >= OkToEnd) FinishDrop(okStart, s);
                }
                Keep(internetBase, s.InternetMs);
            }

            // ---- slow spells (only while answers come back)
            if (internetOk && drop == null)
            {
                double b = Baseline;
                double limit = double.IsNaN(b) ? double.NaN : Math.Max(150, b * 4);
                bool isSlow = !double.IsNaN(limit) && s.InternetMs > limit;
                if (isSlow)
                {
                    if (slowRun == 0) { slowStart = s.Time; slowSamples.Clear(); }
                    slowRun++;
                    normalRun = 0;
                    slowSamples.Add(s);
                    if (slow == null && slowRun >= SlowToStart && !inGrace) slow = new NetDrop { Kind = NetDrop.KindSlow, Start = slowStart, Wireless = s.Wireless };
                    if (slow != null) slow.WorstMs = Math.Max(slow.WorstMs, s.InternetMs);
                }
                else
                {
                    if (normalRun == 0) normalStart = s.Time;
                    normalRun++;
                    if (slow == null) slowRun = 0;
                    else if (normalRun >= SlowToStart) EndSlow(normalStart);
                    if (slow != null) slowSamples.Add(s);
                }
            }

            // ---- DNS (only judged while the internet answers)
            if (s.DnsOk.HasValue && internetOk && drop == null)
            {
                if (!s.DnsOk.Value)
                {
                    if (dnsFailRun == 0) dnsFailStart = s.Time;
                    dnsFailRun++;
                    if (dns == null && dnsFailRun >= DnsFailToStart && !inGrace) dns = new NetDrop { Kind = NetDrop.KindDns, Cause = NetDrop.CauseDns, Start = dnsFailStart, Wireless = s.Wireless };
                }
                else
                {
                    dnsFailRun = 0;
                    EndDns(s.Time);
                }
            }
            last = s;
        }

        /// <summary>Closes anything open (the monitor is stopping) and hands back the last partial minute.</summary>
        public void Stop(DateTime at)
        {
            CloseAll(at, "still going when monitoring stopped");
            FlushMinute();
        }

        void CloseAll(DateTime at, string note)
        {
            if (drop != null) { drop.Note = note; FinishDrop(at, null); }
            EndSlow(at);
            EndDns(at);
            failRun = okRun = slowRun = normalRun = dnsFailRun = 0;
        }

        void FinishDrop(DateTime end, NetSample after)
        {
            drop.End = end;
            drop.Seconds = Math.Max(0, (end - drop.Start).TotalSeconds);
            var during = dropSamples.Where(x => double.IsNaN(x.InternetMs)).ToList();
            if (during.Count == 0) during = dropSamples.ToList();
            drop.Cause = Attribute(during, routerEverAnswered);
            if (beforeTrouble != null && after != null && beforeTrouble.Wireless && after.Wireless && beforeTrouble.Bssid.Length > 0 && after.Bssid.Length > 0 && beforeTrouble.Bssid != after.Bssid)
                drop.Roamed = true;
            Finished.Add(drop);
            drop = null;
            dropSamples.Clear();
        }

        /// <summary>Where a drop happened, from the samples taken while the internet did not answer.</summary>
        public static string Attribute(List<NetSample> during, bool routerEverAnswered)
        {
            if (during.Any(x => !x.AdapterUp || (x.Wireless && !x.WifiConnected))) return NetDrop.CausePc;
            var tested = during.Where(x => x.RouterTested).ToList();
            bool wireless = during.Any(x => x.Wireless);
            if (!routerEverAnswered || tested.Count == 0) return NetDrop.CauseBeyond;
            int answered = tested.Count(x => !double.IsNaN(x.RouterMs));
            if (answered * 2 >= tested.Count) return NetDrop.CauseProvider;
            return wireless ? NetDrop.CauseWifiLink : NetDrop.CauseRouter;
        }

        void EndSlow(DateTime at)
        {
            if (slow != null)
            {
                slow.End = at;
                slow.Seconds = Math.Max(0, (at - slow.Start).TotalSeconds);
                // Slow at the router too = the local link (usually Wi-Fi); slow only beyond it = the modem, the provider or a full upload.
                double rb = RouterBaseline;
                var routerTimes = slowSamples.Where(x => !double.IsNaN(x.RouterMs)).Select(x => x.RouterMs).ToList();
                bool localSlow = routerTimes.Count > 0 && NetProbe.Percentile(routerTimes, 50) > Math.Max(50, double.IsNaN(rb) ? 10 : rb * 4);
                slow.Cause = localSlow ? NetDrop.CauseLocalSlow : NetDrop.CauseUpstreamSlow;
                Finished.Add(slow);
            }
            slow = null;
            slowRun = normalRun = 0;
            slowSamples.Clear();
        }

        void EndDns(DateTime at)
        {
            if (dns != null)
            {
                dns.End = at;
                dns.Seconds = Math.Max(0, (at - dns.Start).TotalSeconds);
                Finished.Add(dns);
            }
            dns = null;
            dnsFailRun = 0;
        }

        static void Keep(List<double> list, double v)
        {
            list.Add(v);
            if (list.Count > 300) list.RemoveAt(0);
        }

        void Minute(NetSample s)
        {
            var start = new DateTime(s.Time.Year, s.Time.Month, s.Time.Day, s.Time.Hour, s.Time.Minute, 0, s.Time.Kind);
            if (minute != null && minute.Time != start) FlushMinute();
            if (minute == null) minute = new NetMinute { Time = start };
            minute.Samples++;
            bool ok = !double.IsNaN(s.InternetMs);
            if (ok)
            {
                minute.InternetOk++;
                minuteInternetSum += s.InternetMs;
                minute.InternetMax = Math.Max(minute.InternetMax, s.InternetMs);
                if (minuteFailRun > 0 && minuteFailRun < FailToStart)
                {
                    minute.Blips++;
                    minute.BlipSeconds += minuteFailRun;
                    if (runRouterTested > 0 && runRouterOk == 0) minute.BlipsLocal++;
                }
                minuteFailRun = runRouterTested = runRouterOk = 0;
            }
            else
            {
                minuteFailRun++;
                if (s.RouterTested) { runRouterTested++; if (!double.IsNaN(s.RouterMs)) runRouterOk++; }
            }
            if (s.RouterTested)
            {
                minute.RouterTested++;
                if (!double.IsNaN(s.RouterMs)) { minute.RouterOk++; minuteRouterSum += s.RouterMs; }
            }
            if (s.Wireless && s.Signal != 0) { minuteSignalSum += s.Signal; minuteSignalCount++; }
        }

        void FlushMinute()
        {
            if (minute == null) return;
            minute.InternetAvg = minute.InternetOk > 0 ? Math.Round(minuteInternetSum / minute.InternetOk, 1) : 0;
            minute.RouterAvg = minute.RouterOk > 0 ? Math.Round(minuteRouterSum / minute.RouterOk, 1) : 0;
            minute.Signal = minuteSignalCount > 0 ? (int)Math.Round(minuteSignalSum / minuteSignalCount) : 0;
            FinishedMinutes.Add(minute);
            minute = null;
            minuteInternetSum = minuteRouterSum = minuteSignalSum = 0;
            minuteSignalCount = 0;
        }
    }

    /// <summary>The monitor's files under %LOCALAPPDATA%\Tweak Bench\logs\network (this PC only; never transferred).</summary>
    public static class NetMonitorLog
    {
        public static string Folder { get { return Path.Combine(Paths.Logs, "network"); } }
        public static string DropsFile { get { return Path.Combine(Folder, "drops.jsonl"); } }
        public static string StatusFile { get { return Path.Combine(Folder, "status.json"); } }
        public static string MinutesFile(DateTime day) { return Path.Combine(Folder, "minutes-" + day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + ".jsonl"); }

        public const int KeepMinuteDays = 35, KeepDropDays = 180;
        static readonly Encoding Utf8 = new UTF8Encoding(false);

        public static string Stamp(DateTime t) { return t == DateTime.MinValue ? "" : new DateTimeOffset(t.Kind == DateTimeKind.Utc ? t.ToLocalTime() : t).ToString("yyyy-MM-ddTHH:mm:ss.fffzzz", CultureInfo.InvariantCulture); }

        public static DateTime ParseTime(string text)
        {
            DateTimeOffset d;
            return !string.IsNullOrEmpty(text) && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out d) ? d.LocalDateTime : DateTime.MinValue;
        }

        public static void Append(string file, IEnumerable<object> items)
        {
            var sb = new StringBuilder();
            foreach (var item in items) sb.Append(Json.Serialize(item)).Append('\n');
            if (sb.Length == 0) return;
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            File.AppendAllText(file, sb.ToString(), Utf8);
        }

        static List<T> ReadLines<T>(string file) where T : class
        {
            var list = new List<T>();
            if (!File.Exists(file)) return list;
            string text;
            try
            {
                using (var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var reader = new StreamReader(fs, Utf8)) text = reader.ReadToEnd();
            }
            catch (Exception) { return list; }
            foreach (string line in text.Split('\n'))
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                try { var x = Json.Deserialize<T>(line); if (x != null) list.Add(x); }
                catch (Exception) { /* a half-written last line */ }
            }
            return list;
        }

        public static List<NetDrop> ReadDrops(DateTime from) { return ReadLines<NetDrop>(DropsFile).Where(d => d.End >= from).OrderBy(d => d.Start).ToList(); }

        public static List<NetMinute> ReadMinutes(DateTime from)
        {
            var list = new List<NetMinute>();
            for (DateTime day = from.Date; day <= DateTime.Now.Date; day = day.AddDays(1))
                list.AddRange(ReadLines<NetMinute>(MinutesFile(day)).Where(m => m.Time >= from));
            return list.OrderBy(m => m.Time).ToList();
        }

        /// <summary>Deletes minute files older than <see cref="KeepMinuteDays"/> and drops older than <see cref="KeepDropDays"/>. Never throws.</summary>
        public static void Prune(DateTime now)
        {
            try
            {
                if (!Directory.Exists(Folder)) return;
                foreach (string f in Directory.GetFiles(Folder, "minutes-*.jsonl"))
                {
                    DateTime day;
                    string stamp = Path.GetFileNameWithoutExtension(f).Substring("minutes-".Length);
                    if (DateTime.TryParseExact(stamp, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out day) && day < now.Date.AddDays(-KeepMinuteDays))
                        try { File.Delete(f); } catch (Exception) { }
                }
                var all = ReadLines<NetDrop>(DropsFile);
                var keep = all.Where(d => d.End >= now.AddDays(-KeepDropDays)).ToList();
                if (keep.Count < all.Count) AtomicFile.WriteAllText(DropsFile, string.Concat(keep.Select(d => Json.Serialize(d) + "\n")));
            }
            catch (Exception) { }
        }
    }

    /// <summary>What the running monitor writes every few seconds for the page to show (status.json).</summary>
    public sealed class NetMonitorStatus
    {
        public int Pid;
        public string Version = "", ExePath = "", StartedText = "", UpdatedText = "";
        /// <summary>starting, online, drop, slow, dns, no-network.</summary>
        public string State = "starting";
        public string SinceText = "";
        public string Adapter = "", Kind = "", Ssid = "";
        public int Signal;
        public double RouterMs = -1, InternetMs = -1;
        public int DropsToday;
        /// <summary>Set when the user started fresh today: DropsToday counts from then, not from midnight.</summary>
        public string CountFromText = "";
        public string LastError = "";

        [ScriptIgnore] public DateTime Updated { get { return NetMonitorLog.ParseTime(UpdatedText); } }

        public static NetMonitorStatus Read()
        {
            try
            {
                string text = AtomicFile.ReadAllTextOrNull(NetMonitorLog.StatusFile);
                return text == null ? null : Json.Deserialize<NetMonitorStatus>(text);
            }
            catch (Exception) { return null; }
        }

        /// <summary>One line for the page: "Online · router 3 ms · internet 18 ms · Wi-Fi Home -58 dBm".</summary>
        public string Line()
        {
            var parts = new List<string>();
            switch (State)
            {
                case "online": parts.Add("Online"); break;
                case "drop": parts.Add("Connection down since " + NetMonitorLog.ParseTime(SinceText).ToString("T", CultureInfo.CurrentCulture)); break;
                case "slow": parts.Add("Slow since " + NetMonitorLog.ParseTime(SinceText).ToString("T", CultureInfo.CurrentCulture)); break;
                case "dns": parts.Add("Name lookups failing since " + NetMonitorLog.ParseTime(SinceText).ToString("T", CultureInfo.CurrentCulture)); break;
                case "no-network": parts.Add("Not connected to a network"); break;
                default: parts.Add("Starting"); break;
            }
            if (RouterMs >= 0) parts.Add("router " + NetProbe.Ms(RouterMs));
            if (InternetMs >= 0) parts.Add("internet " + NetProbe.Ms(InternetMs));
            if (Kind == "Wi-Fi" && Signal != 0) parts.Add("Wi-Fi " + (Ssid.Length > 0 ? Ssid + " " : "") + Signal + " dBm");
            else if (Kind.Length > 0 && Adapter.Length > 0) parts.Add(Kind);
            return string.Join(" · ", parts);
        }
    }

    /// <summary>
    /// Starts, stops and registers the background monitor ("Tweak Bench.exe --net-monitor": no window, normal rights, one copy).
    /// Mirrors the notification helper: a single-instance mutex, a quit event the same user can signal from an elevated Tweak Bench,
    /// and a HKCU Run value so it starts at sign-in. No WPF.
    /// </summary>
    public static class NetMonitorControl
    {
        public const string Argument = "--net-monitor", RunValueName = "Tweak Bench Network Monitor";
        /// <summary>
        /// The single-copy lock and the quit signal. A copy pointed at a private data folder (TWEAKBENCH_DATA, as tests and
        /// scratch builds do) gets its own names, so it can run and be stopped next to the real monitor without touching it.
        /// </summary>
        public static string MutexName { get { return @"Local\TweakBench.NetworkMonitor" + Suffix(); } }
        public static string QuitEventName { get { return @"Local\TweakBench.NetworkMonitor" + Suffix() + ".Quit"; } }

        internal static string Suffix()
        {
            string over = Environment.GetEnvironmentVariable("TWEAKBENCH_DATA");
            if (string.IsNullOrWhiteSpace(over)) return "";
            uint h = 2166136261;
            foreach (char c in over.Trim().TrimEnd('\\', '/').ToLowerInvariant()) { h ^= c; h *= 16777619; }
            return "." + h.ToString("x8");
        }
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

        public static bool IsRunning()
        {
            try { using (Mutex.OpenExisting(MutexName, MutexRights.Synchronize)) return true; }
            catch (WaitHandleCannotBeOpenedException) { return false; }
            catch (UnauthorizedAccessException) { return true; }
            catch (Exception) { return false; }
        }

        /// <summary>Asks the monitor to finish (it saves what it has) and waits up to <paramref name="waitMs"/>. True when it is gone.</summary>
        public static bool Quit(int waitMs)
        {
            if (!IsRunning()) return true;
            try { using (var e = EventWaitHandle.OpenExisting(QuitEventName, EventWaitHandleRights.Modify)) e.Set(); }
            catch (Exception) { }
            var clock = Stopwatch.StartNew();
            while (clock.ElapsedMilliseconds < waitMs) { if (!IsRunning()) return true; Thread.Sleep(50); }
            return !IsRunning();
        }

        public static string Command(string appExe) { return "\"" + appExe + "\" " + Argument; }

        public static string StartupCommand()
        {
            try { using (var key = Registry.CurrentUser.OpenSubKey(RunKey)) return key == null ? null : key.GetValue(RunValueName) as string; }
            catch (Exception) { return null; }
        }

        public static void RegisterStartup(string appExe)
        {
            using (var key = Registry.CurrentUser.CreateSubKey(RunKey)) key.SetValue(RunValueName, Command(appExe), RegistryValueKind.String);
        }

        public static void UnregisterStartup()
        {
            using (var key = Registry.CurrentUser.OpenSubKey(RunKey, true))
                if (key != null && key.GetValue(RunValueName) != null) key.DeleteValue(RunValueName, false);
        }

        /// <summary>Starts the monitor without administrator rights (an elevated caller borrows a normal-rights token).</summary>
        public static bool Start(string appExe, out string error)
        {
            error = "";
            if (string.IsNullOrWhiteSpace(appExe) || !File.Exists(appExe)) { error = "Tweak Bench's program file was not found."; return false; }
            string how;
            if (NormalRights.Start(appExe, Argument, out how)) return true;
            error = "The network monitor could not be started" + (how.Length > 0 ? " (" + how + ")" : "") + ".";
            return false;
        }

        /// <summary>
        /// Brings the monitor in line with the wish. On: the sign-in entry points at this exe, and the running monitor is this version from
        /// this folder (replaced when not). Off: the entry is removed and the monitor stopped. Blocks for a few seconds at most.
        /// </summary>
        public static bool Sync(bool want, string appExe, string version, out string error)
        {
            error = "";
            try
            {
                if (!want)
                {
                    UnregisterStartup();
                    if (!Quit(5000)) { error = "The monitor is still closing."; return false; }
                    return true;
                }
                if (!string.Equals(StartupCommand(), Command(appExe), StringComparison.OrdinalIgnoreCase)) RegisterStartup(appExe);
                if (IsRunning())
                {
                    var st = NetMonitorStatus.Read();
                    bool old = st != null && (st.Version != version || (st.ExePath.Length > 0 && !SamePath(st.ExePath, appExe)));
                    if (!old) return true;
                    if (!Quit(5000)) { error = "The older network monitor did not close. Sign out and in again to update it."; return false; }
                }
                return Start(appExe, out error);
            }
            catch (Exception ex) { error = ex.Message; return false; }
        }

        static bool SamePath(string a, string b)
        {
            try { return string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase); }
            catch (Exception) { return string.Equals(a, b, StringComparison.OrdinalIgnoreCase); }
        }

        static SecurityIdentifier CurrentUser() { using (var me = WindowsIdentity.GetCurrent()) return me.User; }

        internal static Mutex CreateMutex(out bool created)
        {
            try
            {
                var security = new MutexSecurity();
                security.AddAccessRule(new MutexAccessRule(CurrentUser(), MutexRights.Synchronize | MutexRights.Modify | MutexRights.ReadPermissions, AccessControlType.Allow));
                return new Mutex(true, MutexName, out created, security);
            }
            catch (Exception) { return new Mutex(true, MutexName, out created); }
        }

        internal static EventWaitHandle CreateQuitEvent()
        {
            bool created;
            try
            {
                var security = new EventWaitHandleSecurity();
                security.AddAccessRule(new EventWaitHandleAccessRule(CurrentUser(), EventWaitHandleRights.Modify | EventWaitHandleRights.Synchronize | EventWaitHandleRights.ReadPermissions, AccessControlType.Allow));
                return new EventWaitHandle(false, EventResetMode.ManualReset, QuitEventName, out created, security);
            }
            catch (Exception) { return new EventWaitHandle(false, EventResetMode.ManualReset, QuitEventName, out created); }
        }
    }

    /// <summary>The background monitor's loop: one sample a second until asked to quit. Only reads; writes only its own log files.</summary>
    public static class NetMonitor
    {
        public const int DnsEverySeconds = 30, DnsWhileFailingSeconds = 5, StatusEverySeconds = 3, ActivityEverySeconds = 5;

        public static int Run(string version)
        {
            bool created;
            using (Mutex mutex = NetMonitorControl.CreateMutex(out created))
            {
                if (!created) return 0;     // another copy runs
                try
                {
                    using (EventWaitHandle quit = NetMonitorControl.CreateQuitEvent())
                        Loop(version, quit);
                }
                finally { try { mutex.ReleaseMutex(); } catch (Exception) { } }
            }
            return 0;
        }

        static void Loop(string version, WaitHandle quit)
        {
            NetMonitorLog.Prune(DateTime.Now);
            var detector = new DropDetector();
            detector.StartGrace(DateTime.Now);
            var status = new NetMonitorStatus { Pid = Process.GetCurrentProcess().Id, Version = version ?? "", StartedText = NetMonitorLog.Stamp(DateTime.Now) };
            try { status.ExePath = Process.GetCurrentProcess().MainModule.FileName; } catch (Exception) { }
            DateTime today = DateTime.Today, countFrom = CountFrom(DateTime.Now);
            int dropsToday = CountDrops(countFrom);

            string adapterId = null;
            bool lastWireless = false;
            DateTime nextDns = DateTime.MinValue, nextStatus = DateTime.MinValue, nextPrune = DateTime.Now.AddHours(12);
            bool dnsFailing = false;
            var tracker = new ActivityTracker();
            var activity = new List<ActivitySample>();
            DateTime nextActivity = DateTime.MinValue;
            var alertPolicy = new AlertPolicy();
            var alertSettings = AlertSettings.Read();
            DateTime nextAlertRead = DateTime.Now.AddSeconds(30), nextAlertShow = DateTime.MinValue;
            var alertQueue = new Queue<NetAlert>();
            var recentDrops = new List<NetDrop>();
            var recentMinutes = new List<NetMinute>();
            var clock = Stopwatch.StartNew();
            long tick = 0;
            using (var notifier = new TrayNotifier())
            using (var pRouter = new Ping())
            using (var pCf = new Ping())
            using (var pGg = new Ping())
            {
                while (true)
                {
                    DateTime now = DateTime.Now;
                    var s = new NetSample { Time = now };
                    NetPath path = null;
                    try { path = NetProbe.ActivePath(); } catch (Exception ex) { status.LastError = ex.Message; }
                    if (path != null && path.AdapterId != adapterId)
                    {
                        if (adapterId != null) detector.AdapterChanged();
                        adapterId = path.AdapterId;
                        lastWireless = path.Wireless;
                    }
                    s.AdapterUp = path != null;
                    s.Wireless = path != null ? path.Wireless : lastWireless;
                    if (s.Wireless && adapterId != null)
                    {
                        var w = NetProbe.Wifi(adapterId, false);
                        if (w != null && !w.NeedsLocation && w.Error == null)
                        {
                            s.WifiConnected = w.Connected;
                            if (w.Connected) { s.Signal = w.Dbm; s.Bssid = w.Bssid; status.Ssid = w.Ssid; }
                        }
                    }

                    if (path != null)
                    {
                        IPAddress gw = path.Gateway;
                        var tr = gw == null ? null : Task.Run(() => NetProbe.PingOnce(pRouter, gw, 900));
                        var tc = Task.Run(() => NetProbe.PingOnce(pCf, NetProbe.Cloudflare, 900));
                        var tg = Task.Run(() => NetProbe.PingOnce(pGg, NetProbe.Google, 900));
                        try { Task.WaitAll(tr == null ? new Task[] { tc, tg } : new Task[] { tr, tc, tg }, 2000); } catch (Exception) { }
                        if (tr != null) { s.RouterTested = true; s.RouterMs = tr.IsCompleted ? tr.Result : double.NaN; }
                        double a = tc.IsCompleted ? tc.Result : double.NaN, b = tg.IsCompleted ? tg.Result : double.NaN;
                        s.InternetMs = double.IsNaN(a) ? b : double.IsNaN(b) ? a : Math.Min(a, b);

                        if (!double.IsNaN(s.InternetMs) && now >= nextDns && path.Dns.Count > 0)
                        {
                            bool ok = path.Dns.Take(2).Any(d => NetProbe.QueryDns(d, NetProbe.DnsTestName, 2000).Answered);
                            s.DnsOk = ok;
                            dnsFailing = !ok;
                            nextDns = now.AddSeconds(dnsFailing ? DnsWhileFailingSeconds : DnsEverySeconds);
                        }
                    }

                    if (now >= nextActivity)
                    {
                        try { activity.Add(tracker.Sample(now, path != null ? path.AdapterId : adapterId)); }
                        catch (Exception ex) { status.LastError = "Activity: " + ex.Message; }
                        activity.RemoveAll(a => a.Time < now.AddMinutes(-65));
                        nextActivity = now.AddSeconds(ActivityEverySeconds);
                    }

                    detector.Feed(s);
                    if (now.Date != today) { today = now.Date; countFrom = CountFrom(now); dropsToday = CountDrops(countFrom); }
                    Annotate(detector, activity);
                    var justFinished = detector.Finished.ToList();
                    recentDrops.AddRange(justFinished);
                    recentDrops.RemoveAll(d => d.Start < now.AddHours(-1));
                    recentMinutes.AddRange(detector.FinishedMinutes);
                    recentMinutes.RemoveAll(m => m.Time < now.AddMinutes(-60));
                    Save(detector, ref dropsToday, countFrom);

                    // ---- notifications (alerts.json) and a fresh start (marks.jsonl), read every 30 seconds
                    if (now >= nextAlertRead)
                    {
                        alertSettings = AlertSettings.Read();
                        var freshFrom = CountFrom(now);
                        if (freshFrom != countFrom) { countFrom = freshFrom; dropsToday = CountDrops(countFrom); }
                        nextAlertRead = now.AddSeconds(30);
                    }
                    if (alertSettings.Drops || alertSettings.Patterns)
                        foreach (var alert in alertPolicy.Step(now, detector.State, detector.Since, justFinished, recentDrops, recentMinutes.Sum(m => m.Blips), alertSettings))
                            if (alertQueue.Count < 5) alertQueue.Enqueue(alert);
                    if (alertQueue.Count > 0 && now >= nextAlertShow)
                    {
                        var alert = alertQueue.Dequeue();
                        if (!notifier.Show(alert.Title, alert.Text, alert.Kind == "down" || alert.Kind == "flapping")) status.LastError = "Notification: " + notifier.LastError;
                        nextAlertShow = now.AddSeconds(8);
                    }
                    notifier.Tick();

                    if (now >= nextStatus)
                    {
                        status.UpdatedText = NetMonitorLog.Stamp(now);
                        status.State = detector.State;
                        status.SinceText = detector.Since.HasValue ? NetMonitorLog.Stamp(detector.Since.Value) : "";
                        status.Adapter = path != null ? path.Name : "";
                        status.Kind = path != null ? path.Kind : "";
                        status.Signal = s.Signal;
                        status.RouterMs = double.IsNaN(s.RouterMs) ? -1 : s.RouterMs;
                        status.InternetMs = double.IsNaN(s.InternetMs) ? -1 : s.InternetMs;
                        status.DropsToday = dropsToday;
                        status.CountFromText = countFrom > today ? NetMonitorLog.Stamp(countFrom) : "";
                        try { AtomicFile.WriteAllText(NetMonitorLog.StatusFile, Json.Serialize(status)); status.LastError = ""; }
                        catch (Exception ex) { status.LastError = ex.Message; }
                        nextStatus = now.AddSeconds(StatusEverySeconds);
                    }
                    if (now >= nextPrune) { NetMonitorLog.Prune(now); nextPrune = now.AddHours(12); }

                    tick++;
                    long wait = tick * 1000 - clock.ElapsedMilliseconds;
                    if (wait < 0) { tick = clock.ElapsedMilliseconds / 1000 + 1; wait = tick * 1000 - clock.ElapsedMilliseconds; }
                    if (quit.WaitOne((int)Math.Max(1, wait))) break;
                }
            }
            detector.Stop(DateTime.Now);
            Annotate(detector, activity);
            Save(detector, ref dropsToday, countFrom);
            status.State = "stopped";
            status.UpdatedText = NetMonitorLog.Stamp(DateTime.Now);
            try { AtomicFile.WriteAllText(NetMonitorLog.StatusFile, Json.Serialize(status)); } catch (Exception) { }
        }

        /// <summary>Adds the network activity before each finished drop or slow spell, and each finished minute's activity.</summary>
        static void Annotate(DropDetector d, List<ActivitySample> activity)
        {
            if (activity.Count == 0) return;
            foreach (var drop in d.Finished)
                if (drop.Activity == null && drop.Kind != NetDrop.KindDns) drop.Activity = NetActivity.Before(drop.Start, drop.End, activity);
            foreach (var m in d.FinishedMinutes) NetActivity.FillMinute(m, activity);
        }

        /// <summary>Where "drops today" starts: midnight, or the user's fresh start if that was later today.</summary>
        static DateTime CountFrom(DateTime now)
        {
            try { return NetFresh.Start(NetFresh.Latest(NetMarks.Read(), now), now.Date); }
            catch (Exception) { return now.Date; }
        }

        static int CountDrops(DateTime from)
        {
            try { return NetMonitorLog.ReadDrops(from).Count(d => d.Kind == NetDrop.KindDrop && d.Start >= from); }
            catch (Exception) { return 0; }
        }

        static void Save(DropDetector d, ref int dropsToday, DateTime countFrom)
        {
            try
            {
                if (d.Finished.Count > 0)
                {
                    dropsToday += d.Finished.Count(x => x.Kind == NetDrop.KindDrop && x.Start >= countFrom && x.Start.Date == DateTime.Today);
                    NetMonitorLog.Append(NetMonitorLog.DropsFile, d.Finished.Cast<object>());
                    d.Finished.Clear();
                }
                foreach (var day in d.FinishedMinutes.GroupBy(m => m.Time.Date).ToList())
                    NetMonitorLog.Append(NetMonitorLog.MinutesFile(day.Key), day.Cast<object>());
                d.FinishedMinutes.Clear();
            }
            catch (Exception) { /* the disk is full or the folder is locked: keep monitoring, try again next second */ }
        }
    }

    /// <summary>Plain-English report of what the monitor recorded, with where the drops happened and what to do (pure; unit-tested).</summary>
    public static class NetMonitorReport
    {
        public const string Area = "Drop monitor";

        public static string CauseTitle(string cause, bool wireless)
        {
            switch (cause)
            {
                case NetDrop.CausePc: return wireless ? "This PC's Wi-Fi disconnected" : "This PC's network link went down";
                case NetDrop.CauseWifiLink: return "Wi-Fi link to the router";
                case NetDrop.CauseRouter: return "The router stopped answering";
                case NetDrop.CauseProvider: return "Modem or internet provider";
                case NetDrop.CauseBeyond: return "Router or internet provider";
                case NetDrop.CauseDns: return "Name lookups (DNS) failed";
                case NetDrop.CauseLocalSlow: return "Slow between this PC and the router";
                case NetDrop.CauseUpstreamSlow: return "Slow beyond the router";
                default: return "Unknown";
            }
        }

        public static string Explain(string cause, bool wireless)
        {
            switch (cause)
            {
                case NetDrop.CausePc: return wireless ? "Windows reported the Wi-Fi as disconnected, so the drop started at this PC's end of the Wi-Fi link." : "The network adapter lost its link, so the drop started at this PC, the cable or the port it plugs into.";
                case NetDrop.CauseWifiLink: return "The PC stayed connected to Wi-Fi, but the router stopped answering: the Wi-Fi link itself (interference, signal) or the router.";
                case NetDrop.CauseRouter: return "The cable stayed connected, but the router stopped answering: the router froze, restarted or was overloaded.";
                case NetDrop.CauseProvider: return "The router kept answering while the internet did not: the problem was at the modem or the internet provider.";
                case NetDrop.CauseBeyond: return "The internet stopped answering. Your router does not answer pings, so it cannot be told apart from the provider.";
                case NetDrop.CauseDns: return "The internet answered, but the DNS servers did not, so websites could not be found by name.";
                case NetDrop.CauseLocalSlow: return "The router itself answered slowly too, so the delay was on the local link (usually Wi-Fi).";
                case NetDrop.CauseUpstreamSlow: return "The router answered quickly; the delay was beyond it (a full upload or download, the modem or the provider).";
                default: return "";
            }
        }

        public static string Line(NetDrop d)
        {
            string when = d.Start.ToString("ddd d MMM HH:mm:ss", CultureInfo.CurrentCulture);
            string what = d.Kind == NetDrop.KindSlow ? "slow for " + Dur(d.Seconds) + (d.WorstMs > 0 ? " (up to " + NetProbe.Ms(d.WorstMs) + ")" : "")
                : d.Kind == NetDrop.KindDns ? "name lookups failed for " + Dur(d.Seconds) : "down for " + Dur(d.Seconds);
            var extra = new List<string> { CauseTitle(d.Cause, d.Wireless) };
            if (d.SignalBefore != 0) extra.Add("signal before " + d.SignalBefore + " dBm");
            if (d.Roamed) extra.Add("came back on another access point");
            if (!string.IsNullOrEmpty(d.Note)) extra.Add(d.Note);
            string busy = NetActivity.Describe(d.Activity);
            if (busy.Length > 0) extra.Add(busy);
            return when + ": " + what + " - " + string.Join("; ", extra);
        }

        static string Dur(double seconds) { return EventAnalyzer.Duration(TimeSpan.FromSeconds(Math.Max(1, Math.Round(seconds)))); }

        static double MonitoredSeconds(List<NetMinute> minutes) { return minutes.Sum(m => (double)m.Samples); }

        public static string PerHour(double count, double seconds)
        {
            double v = seconds <= 0 ? 0 : count * 3600 / seconds;
            return v.ToString(v < 10 ? "0.#" : "0", CultureInfo.CurrentCulture);
        }

        /// <summary>
        /// Blips: 1-2 seconds in which neither 1.1.1.1 nor 8.8.8.8 answered. Too short to count as drops, but calls, games and streams
        /// stutter, and a line that blips a lot often drops too. Null when nothing was monitored.
        /// </summary>
        public static DiagCheck BlipCheck(List<NetMinute> minutes)
        {
            double monitored = MonitoredSeconds(minutes);
            if (monitored < 600) return null;
            var c = new DiagCheck(Area, "Short blips");
            int blips = minutes.Sum(m => m.Blips);
            if (blips == 0) return c.Set(CheckStatus.Good, "No short blips in " + Dur(monitored) + " of monitoring.");
            double rate = blips * 3600 / monitored;
            c.Set(rate >= 20 ? CheckStatus.Problem : rate >= 4 ? CheckStatus.Warning : CheckStatus.Info,
                blips + " short blip(s), about " + PerHour(blips, monitored) + " an hour: 1 or 2 seconds in which the internet did not answer. Too short to count as drops, but calls, games and streams stutter.");
            foreach (var day in minutes.Where(m => m.Blips > 0).GroupBy(m => m.Time.Date).OrderByDescending(g => g.Key).Take(7))
            {
                double secs = minutes.Where(m => m.Time.Date == day.Key).Sum(m => (double)m.Samples);
                c.Details.Add(day.Key.ToString("ddd d MMM", CultureInfo.CurrentCulture) + ": " + day.Sum(m => m.Blips) + " (" + PerHour(day.Sum(m => m.Blips), secs) + " an hour)");
            }
            var busiest = minutes.Where(m => m.Blips > 0).GroupBy(m => m.Time.Hour).OrderByDescending(g => g.Sum(m => m.Blips)).First();
            if (blips >= 10 && busiest.Sum(m => m.Blips) * 4 >= blips)
                c.Details.Add("Most common between " + busiest.Key.ToString("00") + ":00 and " + ((busiest.Key + 1) % 24).ToString("00") + ":00");
            var known = minutes.Where(m => m.BlipSeconds > 0).ToList();
            int knownBlips = known.Sum(m => m.Blips), local = known.Sum(m => m.BlipsLocal);
            if (knownBlips >= 3)
            {
                c.Details.Add("The router also missed during " + local + " of " + knownBlips);
                if (local * 2 >= knownBlips) c.Advice.Add("The router stopped answering during most blips too, so they happen between this PC and the router: Wi-Fi signal or interference, the cable, or the router itself.");
                else c.Advice.Add("The router kept answering during most blips, so they happen beyond it: at the modem or the provider. A line that blips a lot is often noisy; check the modem's cables (and splitters), restart it, and give the provider these times.");
            }
            if (rate < 4) c.Advice.Add("A few blips an hour are normal on many connections, and some providers drop the odd ping on purpose. Blips matter when they are frequent or when calls and games stutter at the same times.");
            return c;
        }

        /// <summary>One check summarising the monitor's record (for the network check and the page).</summary>
        public static DiagCheck Overview(List<NetDrop> all, List<NetMinute> minutes, DateTime from, DateTime to)
        {
            var c = new DiagCheck(Area, "Drops recorded");
            var drops = all.Where(d => d.Kind == NetDrop.KindDrop).ToList();
            double monitored = MonitoredSeconds(minutes);
            if (drops.Count == 0)
            {
                c.Set(CheckStatus.Good, monitored > 0 ? "No drops in " + Dur(monitored) + " of monitoring." : "No drops recorded.");
            }
            else
            {
                double down = drops.Sum(d => d.Seconds);
                var main = drops.GroupBy(d => d.Cause).OrderByDescending(g => g.Count()).First();
                c.Set(drops.Count >= 3 || down >= 300 ? CheckStatus.Problem : CheckStatus.Warning,
                    drops.Count + (drops.Count == 1 ? " drop" : " drops") + ", " + Dur(down) + " offline in all. Most: " + CauseTitle(main.Key, main.First().Wireless).ToLowerInvariant() + ".");
                foreach (var g in drops.GroupBy(d => d.Cause).OrderByDescending(g => g.Count()))
                    c.Details.Add(g.Count() + " x " + CauseTitle(g.Key, g.First().Wireless) + " (" + Dur(g.Sum(d => d.Seconds)) + ")");
                c.Details.Add("Most recent: " + Line(drops.Last()));
            }
            if (monitored > 0)
            {
                double down = drops.Sum(d => d.Seconds);
                c.Details.Add("Monitored " + Dur(monitored) + "; online " + (100 * Math.Max(0, monitored - down) / monitored).ToString("0.00", CultureInfo.InvariantCulture) + "% of that time");
            }
            int blips = minutes.Sum(m => m.Blips);
            if (blips > 0 && monitored > 0) c.Details.Add(blips + " short blip(s) of 1 or 2 seconds, about " + PerHour(blips, monitored) + " an hour");
            int samples = minutes.Sum(m => m.Samples), answered = minutes.Sum(m => m.InternetOk);
            if (samples > 0) c.Details.Add("The internet answered " + (100.0 * answered / samples).ToString("0.00", CultureInfo.InvariantCulture) + "% of the monitor's tests (blips and drops included)");
            int slow = all.Count(d => d.Kind == NetDrop.KindSlow), dns = all.Count(d => d.Kind == NetDrop.KindDns);
            if (slow > 0) c.Details.Add(slow + " slow spell(s)");
            if (dns > 0) c.Details.Add(dns + " DNS failure(s)");
            c.Details.Add("Only times the monitor was running are covered. Check my network also lists what Windows itself logged (Wi-Fi disconnects, cable link loss).");
            return c;
        }

        /// <summary>The full report for a time range: overview, one check per cause with advice, slow spells, DNS and the log of each event.</summary>
        public static DiagReport Build(List<NetDrop> all, List<NetMinute> minutes, DateTime from, DateTime to)
        {
            var r = new DiagReport { Started = to, Took = TimeSpan.Zero };
            r.Checks.Add(Overview(all, minutes, from, to));
            var drops = all.Where(d => d.Kind == NetDrop.KindDrop).ToList();
            foreach (var g in drops.GroupBy(d => d.Cause).OrderByDescending(g => g.Count()))
            {
                bool wireless = g.Any(d => d.Wireless);
                var c = new DiagCheck(Area, CauseTitle(g.Key, wireless)).Set(g.Count() >= 3 ? CheckStatus.Problem : CheckStatus.Warning,
                    g.Count() + " drop(s), " + Dur(g.Sum(d => d.Seconds)) + " in all. " + Explain(g.Key, wireless));
                Advise(c, g.Key, g.ToList(), wireless);
                r.Checks.Add(c);
            }
            var afterSpike = drops.Where(d => d.Activity != null && d.Activity.Spike).ToList();
            if (afterSpike.Count > 0)
            {
                var suspects = NetActivity.Suspects(drops);
                var c = new DiagCheck(Area, "Drops after heavy network activity").Set(afterSpike.Count * 2 >= drops.Count && afterSpike.Count >= 2 ? CheckStatus.Warning : CheckStatus.Info,
                    afterSpike.Count + " of " + drops.Count + " drop(s) came right after far more network activity than usual on this PC.");
                foreach (var s in suspects) c.Details.Add(s.Item1 + " was the busiest app before " + s.Item2 + " of them");
                foreach (var d in afterSpike.OrderByDescending(d => d.Start).Take(5)) c.Details.Add(d.Start.ToString("ddd d MMM HH:mm", CultureInfo.CurrentCulture) + ": " + NetActivity.Describe(d.Activity));
                bool browser = afterSpike.Any(d => d.Activity.SpikeKind == "connections" && d.Activity.TopApps.Count > 0 && NetActivity.IsBrowser(d.Activity.TopApps[0].Name));
                if (afterSpike.Any(d => d.Activity.SpikeKind == "connections"))
                {
                    c.Advice.Add("Hundreds of new connections in a few seconds can overflow the router's connection table (NAT table) or its processor; cheaper and provider-supplied routers then drop connections or restart. Updating the router's firmware, or using a stronger router, usually fixes it.");
                    if (browser) c.Advice.Add("Opening or reloading many tabs at once does exactly this. Open them in smaller batches, or let the browser load restored tabs only when you click them.");
                }
                if (afterSpike.Any(d => d.Activity.SpikeKind == "download" || d.Activity.SpikeKind == "upload"))
                    c.Advice.Add("A drop that follows a full-speed download or upload points to the router or modem struggling under load (or overheating). Limit the app's speed, turn on SQM/QoS in the router, and check the router is not hot.");
                if (afterSpike.Count * 2 < drops.Count) c.Details.Add("Most drops did not follow a spike, so heavy activity is probably not the main cause.");
                r.Checks.Add(c);
            }
            else if (drops.Count > 0 && drops.Any(d => d.Activity != null))
                r.Checks.Add(new DiagCheck(Area, "Drops after heavy network activity").Set(CheckStatus.Good, "None of the drops followed unusual network activity on this PC, so the apps here are not the likely cause."));
            var blipCheck = BlipCheck(minutes);
            if (blipCheck != null) r.Checks.Add(blipCheck);
            var slow = all.Where(d => d.Kind == NetDrop.KindSlow).ToList();
            if (slow.Count > 0)
            {
                var main = slow.GroupBy(d => d.Cause).OrderByDescending(g => g.Count()).First().Key;
                var c = new DiagCheck(Area, "Slow spells").Set(slow.Count >= 5 ? CheckStatus.Warning : CheckStatus.Info,
                    slow.Count + " time(s) the internet answered far slower than usual for 5 seconds or more. " + Explain(main, slow.Any(d => d.Wireless)));
                int evening = slow.Count(d => d.Start.Hour >= 18 && d.Start.Hour < 24);
                if (main == NetDrop.CauseLocalSlow)
                    c.Advice.Add("Slow spells on the local link are typical of Wi-Fi interference (microwaves, neighbours' networks, Bluetooth) or a weak signal. Try 5 GHz or a cable.");
                else
                {
                    c.Advice.Add("If they happen while someone uploads or downloads (cloud backup, game updates, video calls), the router's queue is filling up (\"bufferbloat\"). Turn on SQM, Smart Queue or QoS in the router.");
                    if (evening * 2 > slow.Count && slow.Count >= 3) c.Advice.Add("Most happen in the evening, when the provider's network is busiest. Tell the provider, with the times below.");
                }
                r.Checks.Add(c);
            }
            var dns = all.Where(d => d.Kind == NetDrop.KindDns).ToList();
            if (dns.Count > 0)
            {
                var c = new DiagCheck(Area, "DNS failures").Set(dns.Count >= 3 ? CheckStatus.Warning : CheckStatus.Info, dns.Count + " time(s) " + Explain(NetDrop.CauseDns, false).ToLowerInvariant().Replace("the internet answered, but ", "the internet worked but "));
                c.Advice.Add("Choose a public DNS (Cloudflare, Google or Quad9) on the Network page; it can be undone.");
                r.Checks.Add(c);
            }
            var log = new DiagCheck(Area, "Every event").Set(CheckStatus.Info, all.Count == 0 ? "Nothing recorded in this time range." : all.Count + " recorded, newest first.");
            foreach (var d in all.OrderByDescending(d => d.Start).Take(100)) log.Details.Add(Line(d));
            if (all.Count > 100) log.Details.Add("… and " + (all.Count - 100) + " older");
            r.Checks.Add(log);
            return r;
        }

        static void Advise(DiagCheck c, string cause, List<NetDrop> drops, bool wireless)
        {
            var signals = drops.Where(d => d.SignalBefore != 0).Select(d => (double)d.SignalBefore).ToList();
            double signal = signals.Count == 0 ? 0 : NetProbe.Percentile(signals, 50);
            if (signal != 0) c.Details.Add("Typical Wi-Fi signal just before: " + Math.Round(signal) + " dBm" + (signal < -75 ? " (weak)" : signal < -67 ? " (fair)" : " (good)"));
            int roamed = drops.Count(d => d.Roamed);
            if (roamed > 0) c.Details.Add(roamed + " came back on another access point or band");
            switch (cause)
            {
                case NetDrop.CausePc:
                    if (wireless)
                    {
                        if (signal != 0 && signal < -72) c.Advice.Add("The signal was weak before these drops. Move the PC or the router, add a mesh point, or use a cable.");
                        c.Advice.Add("Update the Wi-Fi driver from the PC or adapter maker (Intel, Realtek, MediaTek, Qualcomm), not only Windows Update.");
                        c.Advice.Add("In Device Manager > Network adapters > your Wi-Fi adapter > Power Management, untick \"Allow the computer to turn off this device to save power\".");
                        if (roamed > 0) c.Advice.Add("Drops while switching access points point to mesh or band steering. If the router has a setting to split 2.4 GHz and 5 GHz, connecting the PC to one fixed band often stops them.");
                    }
                    else
                    {
                        c.Advice.Add("Try another network cable and another port on the router or switch, and make sure the plug clicks in.");
                        c.Advice.Add("Install the latest network driver from the motherboard or PC maker. Some adapters (for example Intel I225-V and I226-V) need a firmware update from the maker.");
                    }
                    break;
                case NetDrop.CauseWifiLink:
                    if (signal != 0 && signal < -72) c.Advice.Add("The signal was weak before these drops. Move closer, add a mesh point, or use a cable.");
                    c.Advice.Add("To tell the Wi-Fi from the router: if other devices dropped at the same time, it is the router; if only this PC did, it is this PC's Wi-Fi link.");
                    c.Advice.Add("Restart the router and update its firmware. Try 5 GHz, or channel 1, 6 or 11 on 2.4 GHz.");
                    break;
                case NetDrop.CauseRouter:
                    c.Advice.Add("Restart the router and update its firmware. A router that keeps freezing may be overheating (keep it in the open) or failing (its power adapter too).");
                    break;
                case NetDrop.CauseProvider:
                    c.Advice.Add("Your own equipment answered throughout, so the provider's line or the modem is the weak point. Check the modem's cables (and any splitters on a cable or phone line), restart it, and look at its log page for errors.");
                    c.Advice.Add("Give the provider the times: Copy report lists every drop with its length.");
                    break;
                case NetDrop.CauseBeyond:
                    c.Advice.Add("Restart the modem and router. If drops continue, check whether other devices drop at the same times; if they do, give the provider the times from Copy report.");
                    break;
            }
        }

        /// <summary>Recorded drops for screenshots and the demo.</summary>
        public static List<NetDrop> SampleDrops(DateTime now)
        {
            return new List<NetDrop>
            {
                new NetDrop { Kind = NetDrop.KindDrop, Start = now.AddDays(-3).AddHours(-2), End = now.AddDays(-3).AddHours(-2).AddSeconds(41), Seconds = 41, Cause = NetDrop.CausePc, Wireless = true, SignalBefore = -78 },
                new NetDrop { Kind = NetDrop.KindDrop, Start = now.AddDays(-2).AddHours(-5), End = now.AddDays(-2).AddHours(-5).AddSeconds(12), Seconds = 12, Cause = NetDrop.CauseWifiLink, Wireless = true, SignalBefore = -74 },
                new NetDrop { Kind = NetDrop.KindSlow, Start = now.AddDays(-1).AddHours(-4), End = now.AddDays(-1).AddHours(-4).AddSeconds(37), Seconds = 37, Cause = NetDrop.CauseUpstreamSlow, Wireless = true, WorstMs = 612 },
                new NetDrop { Kind = NetDrop.KindDrop, Start = now.AddHours(-3), End = now.AddHours(-3).AddSeconds(95), Seconds = 95, Cause = NetDrop.CausePc, Wireless = true, SignalBefore = -79, Roamed = true },
                new NetDrop { Kind = NetDrop.KindDrop, Start = now.AddHours(-1), End = now.AddHours(-1).AddSeconds(28), Seconds = 28, Cause = NetDrop.CauseRouter, Wireless = false,
                    Activity = NetActivity.Before(now.AddHours(-1), now.AddHours(-1).AddSeconds(28), NetActivity.SampleHistory(now.AddHours(-1))) },
            };
        }
    }
}
