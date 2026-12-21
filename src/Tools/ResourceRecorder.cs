using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using Microsoft.Win32;
using TweakBench.Core;

namespace TweakBench.Tools
{
    /// <summary>One card in a recorded moment: average and highest draw over the interval (watts; NaN = not known) and its load.</summary>
    public sealed class GpuRecord
    {
        public string Name = "";
        public double Watts = double.NaN, MaxWatts = double.NaN, Util = double.NaN;
        public string Short { get { return ResourceNames.ShortGpu(Name); } }
    }

    /// <summary>One app in a recorded moment.</summary>
    public sealed class AppRecord
    {
        public string Key = "", Name = "", Card = "";
        public double Cpu, Gpu;
        public long MemMb, VramMb;
        /// <summary>Network use in Mbps, download and upload (0 when not known or recorded before 1.21.0).</summary>
        public double NetDown, NetUp;
        public double Net { get { return NetDown + NetUp; } }
        public int Procs;
    }

    /// <summary>
    /// One recorded moment (every <see cref="ResourceRecorder.EverySeconds"/> seconds): processor and memory totals, every card, and the apps
    /// that used the most processor, graphics, memory or network. Stored one per line, tab-separated (compact and fast to read back).
    /// </summary>
    public sealed class ResourceRecord
    {
        public DateTime Time;
        public double Cpu;
        public long MemUsedMb, MemTotalMb;
        /// <summary>What the network adapters carried, in Mbps (NaN = not known).</summary>
        public double NetDown = double.NaN, NetUp = double.NaN;
        public bool HasNet { get { return !double.IsNaN(NetDown) && !double.IsNaN(NetUp); } }
        public List<GpuRecord> Gpus = new List<GpuRecord>();
        public List<AppRecord> Apps = new List<AppRecord>();

        /// <summary>All cards' average draw added up (0 when no card reports power).</summary>
        public double Watts { get { return Gpus.Where(g => !double.IsNaN(g.Watts)).Sum(g => g.Watts); } }
        /// <summary>All cards' highest draw in the interval added up.</summary>
        public double PeakWatts { get { return Gpus.Where(g => !double.IsNaN(g.MaxWatts)).Sum(g => g.MaxWatts); } }
        public bool HasWatts { get { return Gpus.Any(g => !double.IsNaN(g.Watts)); } }

        public const string Tag = "r1";

        // ------------------------------------------------------------------ the line format (unit-tested)

        static string Clean(string s) { return (s ?? "").Replace('\t', ' ').Replace('|', '/').Replace(';', ',').Replace('\r', ' ').Replace('\n', ' ').Trim(); }
        static string N(double v, string fmt = "0.#") { return double.IsNaN(v) ? "" : v.ToString(fmt, CultureInfo.InvariantCulture); }
        static double D(string s) { double v; return double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out v) ? v : double.NaN; }
        static long L(string s) { long v; return long.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out v) ? v : 0; }

        /// <summary>r1 TAB unix-ms TAB cpu TAB mem-used-MB TAB mem-total-MB TAB cards (name|W|max W|load;...) TAB app TAB app... (key|name|cpu|gpu|card|MB|VRAM MB|processes|down Mbps|up Mbps).
        /// The adapters' totals are a field of their own, net|down|up: too short to be an app, so versions before 1.21.0 skip it.</summary>
        public string Format()
        {
            var sb = new StringBuilder(512);
            sb.Append(Tag).Append('\t').Append(new DateTimeOffset(Time.Kind == DateTimeKind.Utc ? Time.ToLocalTime() : Time).ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture));
            sb.Append('\t').Append(N(Cpu)).Append('\t').Append(MemUsedMb.ToString(CultureInfo.InvariantCulture)).Append('\t').Append(MemTotalMb.ToString(CultureInfo.InvariantCulture)).Append('\t');
            sb.Append(string.Join(";", Gpus.Select(g => Clean(g.Name) + "|" + N(g.Watts) + "|" + N(g.MaxWatts) + "|" + N(g.Util, "0"))));
            if (HasNet) sb.Append("\tnet|").Append(N(NetDown)).Append('|').Append(N(NetUp));
            foreach (var a in Apps)
            {
                sb.Append('\t').Append(Clean(a.Key)).Append('|').Append(Clean(a.Name)).Append('|').Append(N(a.Cpu)).Append('|').Append(N(a.Gpu, "0"))
                  .Append('|').Append(Clean(a.Card)).Append('|').Append(a.MemMb.ToString(CultureInfo.InvariantCulture)).Append('|').Append(a.VramMb.ToString(CultureInfo.InvariantCulture))
                  .Append('|').Append(a.Procs.ToString(CultureInfo.InvariantCulture));
                if (a.Net >= 0.05) sb.Append('|').Append(N(a.NetDown, "0.##")).Append('|').Append(N(a.NetUp, "0.##"));
            }
            return sb.ToString();
        }

        /// <summary>Reads a line written by <see cref="Format"/>; null for anything else (a half-written last line, a future format).</summary>
        public static ResourceRecord Parse(string line)
        {
            if (string.IsNullOrEmpty(line) || !line.StartsWith(Tag + "\t", StringComparison.Ordinal)) return null;
            var f = line.TrimEnd('\r').Split('\t');
            if (f.Length < 6) return null;
            long ms;
            if (!long.TryParse(f[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out ms)) return null;
            var r = new ResourceRecord { Time = DateTimeOffset.FromUnixTimeMilliseconds(ms).LocalDateTime, Cpu = D(f[2]), MemUsedMb = L(f[3]), MemTotalMb = L(f[4]) };
            if (double.IsNaN(r.Cpu)) return null;
            if (f[5].Length > 0)
                foreach (string g in f[5].Split(';'))
                {
                    var p = g.Split('|');
                    if (p.Length >= 4) r.Gpus.Add(new GpuRecord { Name = p[0], Watts = D(p[1]), MaxWatts = D(p[2]), Util = D(p[3]) });
                }
            for (int i = 6; i < f.Length; i++)
            {
                var p = f[i].Split('|');
                if (p.Length == 3 && p[0] == "net") { r.NetDown = D(p[1]); r.NetUp = D(p[2]); continue; }
                if (p.Length < 8) continue;
                var a = new AppRecord { Key = p[0], Name = p[1], Cpu = Z(D(p[2])), Gpu = Z(D(p[3])), Card = p[4], MemMb = L(p[5]), VramMb = Vram(L(p[6])), Procs = (int)L(p[7]) };
                if (p.Length >= 10) { a.NetDown = Z(D(p[8])); a.NetUp = Z(D(p[9])); }
                r.Apps.Add(a);
            }
            return r;
        }

        /// <summary>Recordings before 1.21.1 could hold impossible video memory (see <see cref="GpuCounters.Smaller"/>): more than 128 GB counts as not known.</summary>
        static long Vram(long mb) { return mb > 128 * 1024 ? 0 : mb; }

        static double Z(double v) { return double.IsNaN(v) ? 0 : v; }

        /// <summary>
        /// What is worth keeping of a reading: the busiest apps by processor (8), graphics (5), video memory (3) and network (5), and the largest by memory (8),
        /// so any of them can be looked up later. Everything else is in the totals.
        /// </summary>
        public static ResourceRecord FromSample(ResourceSample s)
        {
            var r = new ResourceRecord { Time = s.Time, Cpu = Math.Round(s.Cpu, 1), MemUsedMb = s.MemUsedMb, MemTotalMb = s.MemTotalMb, NetDown = R(s.NetDown), NetUp = R(s.NetUp) };
            foreach (var g in s.Gpus)
                r.Gpus.Add(new GpuRecord { Name = g.Name, Watts = R(g.Watts), MaxWatts = R(double.IsNaN(g.MaxWatts) ? g.Watts : g.MaxWatts), Util = double.IsNaN(g.Util) ? double.NaN : Math.Round(g.Util) });
            var keep = new List<AppUse>();
            Action<IEnumerable<AppUse>> add = list => { foreach (var a in list) if (!keep.Contains(a)) keep.Add(a); };
            add(s.Apps.Where(a => a.Cpu >= 0.3).OrderByDescending(a => a.Cpu).Take(8));
            add(s.Apps.Where(a => a.Gpu >= 1).OrderByDescending(a => a.Gpu).Take(5));
            add(s.Apps.Where(a => a.GpuMemory >= 256L << 20).OrderByDescending(a => a.GpuMemory).Take(3));
            add(s.Apps.Where(a => a.Net >= 0.5).OrderByDescending(a => a.Net).Take(5));   // NaN (not known) is never >= 0.5
            add(s.Apps.OrderByDescending(a => a.Memory).Take(8));
            foreach (var a in keep.OrderByDescending(a => a.Cpu).ThenByDescending(a => a.Memory))
                r.Apps.Add(new AppRecord { Key = a.Key, Name = a.Name, Cpu = Math.Round(a.Cpu, 1), Gpu = Math.Round(a.Gpu), Card = a.GpuCard ?? "", MemMb = a.Memory >> 20, VramMb = a.GpuMemory >> 20, Procs = a.Processes,
                    NetDown = double.IsNaN(a.Net) ? 0 : Math.Round(a.NetDown, 2), NetUp = double.IsNaN(a.Net) ? 0 : Math.Round(a.NetUp, 2) });
            return r;
        }

        static double R(double v) { return double.IsNaN(v) ? v : Math.Round(v, 1); }
    }

    /// <summary>
    /// The recorder's files under %LOCALAPPDATA%\Tweak Bench\logs\resources (this PC only; never transferred): one file per day,
    /// resources-yyyy-MM-dd.tsv, compressed to .tsv.gz once the day is over, kept for <see cref="AppSettings.ResourceKeepDays"/> days
    /// and never more than <see cref="MaxBytes"/> in all.
    /// </summary>
    public static class ResourceLog
    {
        public static string Folder { get { return Path.Combine(Paths.Logs, "resources"); } }
        public static string StatusFile { get { return Path.Combine(Folder, "status.json"); } }
        public static string DayFile(DateTime day) { return Path.Combine(Folder, "resources-" + day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + ".tsv"); }

        public const long MaxBytes = 1L << 30;
        public static readonly int[] KeepChoices = { 7, 14, 30, 90 };
        static readonly Encoding Utf8 = new UTF8Encoding(false);

        static string checkedFile;

        public static void Append(ResourceRecord r)
        {
            Directory.CreateDirectory(Folder);
            string file = DayFile(r.Time.Date);
            string line = r.Format() + "\n";
            // The first write to a file in this process: a line cut short by a crash or power loss must not swallow this one.
            if (file != checkedFile)
            {
                checkedFile = file;
                if (!EndsWithNewline(file)) line = "\n" + line;
            }
            File.AppendAllText(file, line, Utf8);
        }

        static bool EndsWithNewline(string file)
        {
            try
            {
                using (var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    if (fs.Length == 0) return true;
                    fs.Seek(-1, SeekOrigin.End);
                    return fs.ReadByte() == '\n';
                }
            }
            catch (FileNotFoundException) { return true; }
            catch (Exception) { return true; }
        }

        /// <summary>Every recorded moment from <paramref name="from"/> to <paramref name="to"/>, oldest first. Never throws.</summary>
        public static List<ResourceRecord> Read(DateTime from, DateTime to)
        {
            var list = new List<ResourceRecord>();
            for (DateTime day = from.Date; day <= to.Date; day = day.AddDays(1))
                foreach (var r in ReadDay(day))
                    if (r.Time >= from && r.Time <= to) list.Add(r);
            return list.OrderBy(r => r.Time).ToList();
        }

        static IEnumerable<ResourceRecord> ReadDay(DateTime day)
        {
            string plain = DayFile(day), packed = plain + ".gz";
            string text = null;
            try
            {
                if (File.Exists(plain))
                    using (var fs = new FileStream(plain, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    using (var reader = new StreamReader(fs, Utf8)) text = reader.ReadToEnd();
                else if (File.Exists(packed))
                    using (var fs = new FileStream(packed, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    using (var gz = new GZipStream(fs, CompressionMode.Decompress))
                    using (var reader = new StreamReader(gz, Utf8)) text = reader.ReadToEnd();
            }
            catch (Exception) { }
            if (text == null) yield break;
            foreach (string line in text.Split('\n'))
            {
                var r = ResourceRecord.Parse(line);
                if (r != null) yield return r;
            }
        }

        /// <summary>The first and last day with a file (null when there is none).</summary>
        public static DateTime? FirstDay()
        {
            var days = Days();
            return days.Count == 0 ? (DateTime?)null : days.Min();
        }

        public static List<DateTime> Days()
        {
            var list = new List<DateTime>();
            try
            {
                if (!Directory.Exists(Folder)) return list;
                foreach (string f in Directory.GetFiles(Folder, "resources-*.tsv*"))
                {
                    DateTime day;
                    if (TryDay(f, out day) && !list.Contains(day)) list.Add(day);
                }
            }
            catch (Exception) { }
            return list.OrderBy(d => d).ToList();
        }

        static bool TryDay(string file, out DateTime day)
        {
            string n = Path.GetFileName(file);
            day = DateTime.MinValue;
            if (!n.StartsWith("resources-", StringComparison.OrdinalIgnoreCase) || n.Length < "resources-".Length + 10) return false;
            return DateTime.TryParseExact(n.Substring("resources-".Length, 10), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out day);
        }

        /// <summary>Bytes the recordings take.</summary>
        public static long Size()
        {
            try { return Directory.Exists(Folder) ? Directory.GetFiles(Folder, "resources-*.tsv*").Sum(f => new FileInfo(f).Length) : 0; }
            catch (Exception) { return 0; }
        }

        /// <summary>
        /// Compresses finished days, deletes days older than <paramref name="keepDays"/>, and then the oldest days while everything is over
        /// <paramref name="maxBytes"/> (today is never deleted). Never throws.
        /// </summary>
        public static void Tidy(DateTime now, int keepDays, long maxBytes = MaxBytes)
        {
            try
            {
                if (!Directory.Exists(Folder)) return;
                foreach (string f in Directory.GetFiles(Folder, "resources-*.tsv"))
                {
                    DateTime day;
                    if (!TryDay(f, out day) || day >= now.Date) continue;
                    string gz = f + ".gz", tmp = gz + ".tmp";
                    try
                    {
                        using (var output = new FileStream(tmp, FileMode.Create, FileAccess.Write))
                        using (var zip = new GZipStream(output, CompressionLevel.Optimal))
                        {
                            // A day already packed (the recorder wrote again after midnight, for example after sleep): keep both sets of lines.
                            if (File.Exists(gz))
                            {
                                using (var old = new FileStream(gz, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                                using (var unzip = new GZipStream(old, CompressionMode.Decompress)) unzip.CopyTo(zip);
                                zip.WriteByte((byte)'\n');   // the packed day may end in a cut-short line; empty lines are skipped
                            }
                            using (var input = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite)) input.CopyTo(zip);
                        }
                        if (File.Exists(gz)) File.Replace(tmp, gz, null); else File.Move(tmp, gz);
                        File.Delete(f);
                    }
                    catch (Exception) { try { File.Delete(tmp); } catch (Exception) { } }
                }
                var files = Directory.GetFiles(Folder, "resources-*.tsv*").Select(f => { DateTime d; return TryDay(f, out d) ? new { File = f, Day = d } : null; })
                    .Where(x => x != null).OrderBy(x => x.Day).ToList();
                foreach (var x in files.Where(x => x.Day < now.Date.AddDays(-Math.Max(1, keepDays) + 1)).ToList())
                    try { File.Delete(x.File); files.Remove(x); } catch (Exception) { }
                long total = files.Sum(x => new FileInfo(x.File).Length);
                foreach (var x in files.Where(x => x.Day < now.Date).ToList())
                {
                    if (total <= maxBytes) break;
                    long len = new FileInfo(x.File).Length;
                    try { File.Delete(x.File); total -= len; } catch (Exception) { }
                }
                foreach (string tmp in Directory.GetFiles(Folder, "*.tmp")) try { File.Delete(tmp); } catch (Exception) { }
            }
            catch (Exception) { }
        }
    }

    /// <summary>What the running recorder writes every few seconds for the page (status.json).</summary>
    public sealed class ResourceRecorderStatus
    {
        public int Pid;
        public string Version = "", ExePath = "", StartedText = "", UpdatedText = "";
        /// <summary>recording, stopped.</summary>
        public string State = "recording";
        public int RecordsToday;
        public string LastError = "";
        [ScriptIgnore] public DateTime Updated { get { return NetMonitorLog.ParseTime(UpdatedText); } }
        [ScriptIgnore] public DateTime Started { get { return NetMonitorLog.ParseTime(StartedText); } }

        public static ResourceRecorderStatus Read()
        {
            try
            {
                string text = AtomicFile.ReadAllTextOrNull(ResourceLog.StatusFile);
                return text == null ? null : Json.Deserialize<ResourceRecorderStatus>(text);
            }
            catch (Exception) { return null; }
        }
    }

    /// <summary>
    /// Starts, stops and registers the background recorder ("Tweak Bench.exe --resource-recorder": no window, normal rights, one copy, a HKCU
    /// Run value so it starts at sign-in). Mirrors the network monitor's control.
    /// </summary>
    public static class ResourceRecorderControl
    {
        public const string Argument = "--resource-recorder", RunValueName = "Tweak Bench Resource Recorder";
        public static string MutexName { get { return @"Local\TweakBench.ResourceRecorder" + NetMonitorControl.Suffix(); } }
        public static string QuitEventName { get { return @"Local\TweakBench.ResourceRecorder" + NetMonitorControl.Suffix() + ".Quit"; } }
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

        public static bool IsRunning()
        {
            try { using (Mutex.OpenExisting(MutexName, MutexRights.Synchronize)) return true; }
            catch (WaitHandleCannotBeOpenedException) { return false; }
            catch (UnauthorizedAccessException) { return true; }
            catch (Exception) { return false; }
        }

        /// <summary>Asks the recorder to finish and waits up to <paramref name="waitMs"/>. True when it is gone.</summary>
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

        public static bool Start(string appExe, out string error)
        {
            error = "";
            if (string.IsNullOrWhiteSpace(appExe) || !File.Exists(appExe)) { error = "Tweak Bench's program file was not found."; return false; }
            string how;
            if (NormalRights.Start(appExe, Argument, out how)) return true;
            error = "The recorder could not be started" + (how.Length > 0 ? " (" + how + ")" : "") + ".";
            return false;
        }

        /// <summary>On: the sign-in entry points at this exe and this version runs. Off: the entry is removed and the recorder stopped.</summary>
        public static bool Sync(bool want, string appExe, string version, out string error)
        {
            error = "";
            try
            {
                if (!want)
                {
                    UnregisterStartup();
                    if (!Quit(5000)) { error = "The recorder is still closing."; return false; }
                    return true;
                }
                if (!string.Equals(StartupCommand(), Command(appExe), StringComparison.OrdinalIgnoreCase)) RegisterStartup(appExe);
                if (IsRunning())
                {
                    var st = ResourceRecorderStatus.Read();
                    bool old = st != null && (st.Version != version || (st.ExePath.Length > 0 && !SamePath(st.ExePath, appExe)));
                    if (!old) return true;
                    if (!Quit(5000)) { error = "The older recorder did not close. Sign out and in again to update it."; return false; }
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

    /// <summary>
    /// The background recorder: card power every second, and every <see cref="EverySeconds"/> seconds one record of the whole PC. Only reads;
    /// writes only its own files. Runs with efficiency mode (EcoQoS) so it costs as little power as possible.
    /// </summary>
    public static class ResourceRecorder
    {
        public const int EverySeconds = 5, PowerEverySeconds = 1, StatusEverySeconds = 15;

        [StructLayout(LayoutKind.Sequential)] struct PowerThrottlingState { public uint Version, ControlMask, StateMask; }
        [DllImport("kernel32.dll")] static extern bool SetProcessInformation(IntPtr process, int infoClass, ref PowerThrottlingState info, int size);

        public static int Run(string version)
        {
            bool created;
            using (Mutex mutex = ResourceRecorderControl.CreateMutex(out created))
            {
                if (!created) return 0;
                try
                {
                    using (EventWaitHandle quit = ResourceRecorderControl.CreateQuitEvent())
                        Loop(version, quit);
                }
                finally { try { mutex.ReleaseMutex(); } catch (Exception) { } }
            }
            return 0;
        }

        static int KeepDays()
        {
            try { return Math.Max(1, AppSettings.Load().ResourceKeepDays); } catch (Exception) { return 30; }
        }

        static void Efficient()
        {
            try
            {
                var s = new PowerThrottlingState { Version = 1, ControlMask = 1, StateMask = 1 };   // PROCESS_POWER_THROTTLING_EXECUTION_SPEED on
                SetProcessInformation(Process.GetCurrentProcess().Handle, 4, ref s, Marshal.SizeOf(typeof(PowerThrottlingState)));
            }
            catch (Exception) { }
        }

        /// <summary>Card power readings over one interval, averaged (and the highest second kept) per card.</summary>
        public sealed class PowerAverager
        {
            sealed class Acc { public string Name; public double Sum, Max = double.NaN, Util, Limit = double.NaN; public int N, UtilN; }
            readonly List<Acc> cards = new List<Acc>();

            public void Add(IEnumerable<GpuReading> readings)
            {
                int i = 0;
                foreach (var g in readings)
                {
                    if (i >= cards.Count) cards.Add(new Acc { Name = g.Name });
                    var a = cards[i++];
                    a.Name = g.Name;
                    if (!double.IsNaN(g.Watts)) { a.Sum += g.Watts; a.N++; a.Max = double.IsNaN(a.Max) ? g.Watts : Math.Max(a.Max, g.Watts); }
                    if (!double.IsNaN(g.Util)) { a.Util += g.Util; a.UtilN++; }
                    if (!double.IsNaN(g.LimitW)) a.Limit = g.LimitW;
                }
            }

            /// <summary>The averages so far (then starts again). Empty when nothing was added.</summary>
            public List<GpuReading> Take()
            {
                var list = cards.Select(a => new GpuReading { Name = a.Name, Watts = a.N > 0 ? a.Sum / a.N : double.NaN, MaxWatts = a.Max, Util = a.UtilN > 0 ? a.Util / a.UtilN : double.NaN, LimitW = a.Limit }).ToList();
                cards.Clear();
                return list;
            }
        }

        static void Loop(string version, WaitHandle quit)
        {
            Efficient();
            ResourceLog.Tidy(DateTime.Now, KeepDays());
            var status = new ResourceRecorderStatus { Pid = Process.GetCurrentProcess().Id, Version = version ?? "", StartedText = NetMonitorLog.Stamp(DateTime.Now) };
            try { status.ExePath = Process.GetCurrentProcess().MainModule.FileName; } catch (Exception) { }
            DateTime today = DateTime.Today, nextRecord = DateTime.Now.AddSeconds(EverySeconds), nextStatus = DateTime.MinValue, nextTidy = DateTime.Now.AddHours(6);
            int recordsToday = 0;
            var power = new PowerAverager();
            var clock = Stopwatch.StartNew();
            long tick = 0;
            using (var sampler = new ResourceSampler())
            {
                try { sampler.Sample(new List<GpuReading>()); } catch (Exception ex) { status.LastError = ex.Message; }   // the baseline for processor shares
                while (true)
                {
                    DateTime now = DateTime.Now;
                    try { power.Add(Nvml.Read()); } catch (Exception) { }

                    if (now >= nextRecord)
                    {
                        nextRecord = now.AddSeconds(EverySeconds);
                        try
                        {
                            var s = sampler.Sample(power.Take());
                            if (s.HasCpu)
                            {
                                var r = ResourceRecord.FromSample(s);
                                if (r.Time.Date != today) { today = r.Time.Date; recordsToday = 0; ResourceLog.Tidy(now, KeepDays()); }
                                ResourceLog.Append(r);
                                recordsToday++;
                                status.LastError = "";
                            }
                        }
                        catch (Exception ex) { status.LastError = ex.Message; }
                    }

                    if (now >= nextStatus)
                    {
                        status.UpdatedText = NetMonitorLog.Stamp(now);
                        status.State = "recording";
                        status.RecordsToday = recordsToday;
                        try { AtomicFile.WriteAllText(ResourceLog.StatusFile, Json.Serialize(status)); } catch (Exception) { }
                        nextStatus = now.AddSeconds(StatusEverySeconds);
                    }
                    if (now >= nextTidy) { ResourceLog.Tidy(now, KeepDays()); nextTidy = now.AddHours(6); }

                    tick++;
                    long wait = tick * 1000L * PowerEverySeconds - clock.ElapsedMilliseconds;
                    if (wait < 0) { tick = clock.ElapsedMilliseconds / 1000 + 1; wait = tick * 1000 - clock.ElapsedMilliseconds; }
                    if (quit.WaitOne((int)Math.Max(1, wait))) break;
                }
            }
            status.State = "stopped";
            status.UpdatedText = NetMonitorLog.Stamp(DateTime.Now);
            try { Directory.CreateDirectory(ResourceLog.Folder); AtomicFile.WriteAllText(ResourceLog.StatusFile, Json.Serialize(status)); } catch (Exception) { }
        }
    }

    /// <summary>An app's share of a stretch of time, for the charts and the report.</summary>
    public sealed class AppSpan
    {
        public string Key = "", Name = "", Card = "";
        /// <summary>Average processor and graphics share over the stretch (moments it was not listed count as 0).</summary>
        public double Cpu, Gpu;
        /// <summary>Average memory and video memory (MB).</summary>
        public double MemMb, VramMb;
        /// <summary>Average network use, download plus upload (Mbps).</summary>
        public double Net;
        public double PeakCpu, PeakGpu, PeakNet;
        public long PeakMemMb;
        public int MaxProcs;
    }

    /// <summary>A stretch of the timeline (one bar of a chart).</summary>
    public sealed class ResourceBucket
    {
        public DateTime Start, End;
        public int Count;
        public bool HasData { get { return Count > 0; } }
        public double Cpu, MemUsedMb, MemTotalMb;
        /// <summary>The adapters' average download and upload in Mbps (NaN when not recorded).</summary>
        public double NetDown = double.NaN, NetUp = double.NaN;
        public bool HasNet { get { return !double.IsNaN(NetDown); } }
        /// <summary>Per card (by name): average draw, highest draw, average load.</summary>
        public Dictionary<string, double> Watts = new Dictionary<string, double>(), PeakWatts = new Dictionary<string, double>(), Util = new Dictionary<string, double>();
        public Dictionary<string, AppSpan> Apps = new Dictionary<string, AppSpan>(StringComparer.OrdinalIgnoreCase);
        /// <summary>The moment with the highest card power (or processor use) in the stretch.</summary>
        public ResourceRecord Peak;
    }

    /// <summary>A notable moment: the highest card power, processor or memory in a stretch.</summary>
    public sealed class ResourcePeak
    {
        public string Kind = "";   // power, cpu, memory
        public ResourceRecord Record;
        public string Title = "";
    }

    /// <summary>Turns records into chart buckets, peaks and plain-English text (pure; unit-tested).</summary>
    public static class ResourceTimeline
    {
        /// <summary>Card names in the order they appear (the 5090 keeps its colour on every chart).</summary>
        public static List<string> Cards(IEnumerable<ResourceRecord> records)
        {
            var list = new List<string>();
            foreach (var r in records) foreach (var g in r.Gpus) if (!list.Contains(g.Name)) list.Add(g.Name);
            return list;
        }

        /// <summary>Apps over a stretch: averages (absent = 0) and peaks.</summary>
        public static Dictionary<string, AppSpan> Combine(IList<ResourceRecord> records)
        {
            var d = new Dictionary<string, AppSpan>(StringComparer.OrdinalIgnoreCase);
            if (records.Count == 0) return d;
            foreach (var r in records)
                foreach (var a in r.Apps)
                {
                    AppSpan s;
                    if (!d.TryGetValue(a.Key, out s)) d[a.Key] = s = new AppSpan { Key = a.Key, Name = a.Name };
                    s.Cpu += a.Cpu; s.Gpu += a.Gpu; s.MemMb += a.MemMb; s.VramMb += a.VramMb; s.Net += a.Net; s.PeakNet = Math.Max(s.PeakNet, a.Net);
                    if (a.Gpu > s.PeakGpu && a.Card.Length > 0) s.Card = a.Card;
                    s.PeakCpu = Math.Max(s.PeakCpu, a.Cpu); s.PeakGpu = Math.Max(s.PeakGpu, a.Gpu); s.PeakMemMb = Math.Max(s.PeakMemMb, a.MemMb);
                    s.MaxProcs = Math.Max(s.MaxProcs, a.Procs);
                }
            foreach (var s in d.Values) { s.Cpu /= records.Count; s.Gpu /= records.Count; s.MemMb /= records.Count; s.VramMb /= records.Count; s.Net /= records.Count; }
            return d;
        }

        /// <summary>Splits <paramref name="from"/>..<paramref name="to"/> into <paramref name="count"/> equal stretches (empty ones have no data).</summary>
        public static List<ResourceBucket> Buckets(IList<ResourceRecord> records, DateTime from, DateTime to, int count)
        {
            count = Math.Max(1, count);
            var list = new List<ResourceBucket>();
            double span = Math.Max(1, (to - from).TotalSeconds);
            var groups = new List<ResourceRecord>[count];
            for (int i = 0; i < count; i++) groups[i] = new List<ResourceRecord>();
            foreach (var r in records)
            {
                if (r.Time < from || r.Time > to) continue;
                int i = (int)Math.Floor((r.Time - from).TotalSeconds / span * count);
                groups[Math.Max(0, Math.Min(count - 1, i))].Add(r);
            }
            for (int i = 0; i < count; i++)
            {
                var g = groups[i];
                var b = new ResourceBucket { Start = from.AddSeconds(span * i / count), End = from.AddSeconds(span * (i + 1) / count), Count = g.Count };
                if (g.Count > 0)
                {
                    b.Cpu = g.Average(r => r.Cpu);
                    b.MemUsedMb = g.Average(r => (double)r.MemUsedMb);
                    b.MemTotalMb = g.Max(r => r.MemTotalMb);
                    var net = g.Where(r => r.HasNet).ToList();
                    if (net.Count > 0) { b.NetDown = net.Average(r => r.NetDown); b.NetUp = net.Average(r => r.NetUp); }
                    foreach (string card in Cards(g))
                    {
                        var w = g.SelectMany(r => r.Gpus.Where(x => x.Name == card)).ToList();
                        var avg = w.Where(x => !double.IsNaN(x.Watts)).ToList();
                        if (avg.Count > 0) b.Watts[card] = avg.Average(x => x.Watts);
                        var peak = w.Where(x => !double.IsNaN(x.MaxWatts)).ToList();
                        if (peak.Count > 0) b.PeakWatts[card] = peak.Max(x => x.MaxWatts);
                        var util = w.Where(x => !double.IsNaN(x.Util)).ToList();
                        if (util.Count > 0) b.Util[card] = util.Average(x => x.Util);
                    }
                    b.Apps = Combine(g);
                    b.Peak = g.OrderByDescending(r => r.PeakWatts).ThenByDescending(r => r.Cpu).First();
                }
                list.Add(b);
            }
            return list;
        }

        /// <summary>
        /// Up to <paramref name="n"/> apps that matter most over the records, for the chart colours: each app's best share of processor,
        /// graphics, memory or network against the busiest app on that measure (network from 10 Mbps, so small talk never earns a colour).
        /// </summary>
        public static List<string> TopApps(IList<ResourceRecord> records, int n)
        {
            var spans = Combine(records).Values.ToList();
            if (spans.Count == 0) return new List<string>();
            double cpu = Math.Max(0.01, spans.Max(s => s.Cpu)), gpu = Math.Max(0.01, spans.Max(s => s.Gpu)), mem = Math.Max(1, spans.Max(s => s.MemMb)), net = Math.Max(10, spans.Max(s => s.Net));
            return spans.OrderByDescending(s => Math.Max(s.Cpu / cpu, Math.Max(s.Gpu / gpu, Math.Max(0.8 * s.MemMb / mem, 0.8 * s.Net / net)))).Take(n).Select(s => s.Key).ToList();
        }

        /// <summary>
        /// Notable moments: the highest card power, processor and memory, each at least <paramref name="apart"/> from the next of its kind, at most
        /// <paramref name="perKind"/> of each. Power peaks only when cards report power.
        /// </summary>
        public static List<ResourcePeak> Peaks(IList<ResourceRecord> records, int perKind = 3, TimeSpan? apart = null)
        {
            var gap = apart ?? TimeSpan.FromMinutes(2);
            var list = new List<ResourcePeak>();
            Action<string, Func<ResourceRecord, double>, double, Func<ResourceRecord, string>> pick = (kind, value, floor, title) =>
            {
                var taken = new List<ResourceRecord>();
                foreach (var r in records.Where(r => value(r) >= floor).OrderByDescending(value))
                {
                    if (taken.Any(t => Math.Abs((t.Time - r.Time).TotalSeconds) < gap.TotalSeconds)) continue;
                    taken.Add(r);
                    list.Add(new ResourcePeak { Kind = kind, Record = r, Title = title(r) });
                    if (taken.Count >= perKind) break;
                }
            };
            if (records.Any(r => r.HasWatts)) pick("power", r => r.PeakWatts, 1, r => "Cards drew up to " + W(r.PeakWatts) + (r.Gpus.Count > 1 ? " (" + string.Join(", ", r.Gpus.Where(g => !double.IsNaN(g.MaxWatts)).Select(g => g.Short + " " + W(g.MaxWatts))) + ")" : ""));
            pick("cpu", r => r.Cpu, 20, r => "Processor " + Pct(r.Cpu) + " busy");
            pick("memory", r => r.MemUsedMb, 1, r => "Memory " + Gb(r.MemUsedMb) + " of " + Gb(r.MemTotalMb) + " in use");
            return list;
        }

        // ------------------------------------------------------------------ text

        /// <summary>"Mon 7 Dec, 3:02:15 PM": the date part (a custom format, or null for none) and the time with seconds.</summary>
        public static string When(DateTime t, string date)
        {
            string time = t.ToString("T", CultureInfo.CurrentCulture);
            return string.IsNullOrEmpty(date) ? time : t.ToString(date, CultureInfo.CurrentCulture) + ", " + time;
        }

        public static string W(double w) { return double.IsNaN(w) ? "?" : Math.Round(w).ToString("N0", CultureInfo.CurrentCulture) + " W"; }
        public static string Pct(double v) { return (v >= 10 || v == 0 ? Math.Round(v).ToString("0", CultureInfo.CurrentCulture) : v.ToString("0.0", CultureInfo.CurrentCulture)) + "%"; }
        public static string Gb(double mb) { return mb >= 10240 ? (mb / 1024).ToString("0", CultureInfo.CurrentCulture) + " GB" : mb >= 1024 ? (mb / 1024).ToString("0.0", CultureInfo.CurrentCulture) + " GB" : Math.Round(mb).ToString("0", CultureInfo.CurrentCulture) + " MB"; }

        public static string Mbps(double v) { return double.IsNaN(v) ? "?" : v.ToString(v < 10 ? "0.0" : "N0", CultureInfo.CurrentCulture) + " Mbps"; }
        /// <summary>"network 412 Mbps down, 3.1 Mbps up".</summary>
        public static string NetText(double down, double up) { return "network " + Mbps(down) + " down, " + Mbps(up) + " up"; }

        /// <summary>The apps worth naming at one moment: busy on processor, graphics or the network, or very large. Most first.</summary>
        public static List<AppRecord> Notable(ResourceRecord r, int max = 6)
        {
            return r.Apps.Where(a => a.Cpu >= 1 || a.Gpu >= 5 || a.MemMb >= 4096 || a.Net >= 20)
                .OrderByDescending(a => Math.Max(a.Cpu * 2, Math.Max(a.Gpu, Math.Max(a.MemMb / 1024.0, Math.Min(100, a.Net / 5))))).Take(max).ToList();
        }

        /// <summary>"Chrome: processor 48%, memory 68 GB, 221 processes".</summary>
        public static string AppLine(AppRecord a)
        {
            var parts = new List<string>();
            if (a.Cpu >= 0.5) parts.Add("processor " + Pct(a.Cpu));
            if (a.Gpu >= 1) parts.Add("graphics " + Pct(a.Gpu) + (a.Card.Length > 0 ? " on " + a.Card : ""));
            if (a.MemMb > 0) parts.Add("memory " + Gb(a.MemMb));
            if (a.VramMb >= 512) parts.Add("video memory " + Gb(a.VramMb));
            if (a.Net >= 1) parts.Add(NetText(a.NetDown, a.NetUp));
            if (a.Procs > 1) parts.Add(a.Procs.ToString("N0", CultureInfo.CurrentCulture) + " processes");
            return a.Name + ": " + string.Join(", ", parts);
        }

        /// <summary>One moment in plain words: the totals, each card, then the apps that used the most.</summary>
        public static List<string> Describe(ResourceRecord r)
        {
            var lines = new List<string>
            {
                When(r.Time, "ddd d MMM"),
                "Processor " + Pct(r.Cpu) + " · memory " + Gb(r.MemUsedMb) + " of " + Gb(r.MemTotalMb) + (r.HasNet ? " · " + NetText(r.NetDown, r.NetUp) : ""),
            };
            foreach (var g in r.Gpus)
                lines.Add(g.Short + ": " + (double.IsNaN(g.Watts) ? "" : W(g.Watts) + (g.MaxWatts > g.Watts + 5 ? " (up to " + W(g.MaxWatts) + ")" : "") + ", ") + "load " + (double.IsNaN(g.Util) ? "?" : Pct(g.Util)));
            foreach (var a in Notable(r)) lines.Add("   " + AppLine(a));
            return lines;
        }

        /// <summary>A copyable report of a stretch (also --resource-report): the busiest moments and the apps behind them.</summary>
        public static string Report(IList<ResourceRecord> records, DateTime from, DateTime to, string title)
        {
            var sb = new StringBuilder();
            sb.AppendLine(title);
            sb.AppendLine(When(from, "ddd d MMM yyyy") + " to " + When(to, from.Date == to.Date ? null : "ddd d MMM yyyy"));
            if (records.Count == 0) { sb.AppendLine("Nothing was recorded in this time. Is the recorder on?"); return sb.ToString(); }
            var gaps = Gaps(records, from, to);
            sb.AppendLine(records.Count.ToString("N0", CultureInfo.CurrentCulture) + " readings" + (gaps.Count > 0 ? "; not recorded: " + string.Join(", ", gaps.Take(5).Select(g => g.Item1.ToString("t", CultureInfo.CurrentCulture) + "–" + g.Item2.ToString("t", CultureInfo.CurrentCulture))) + (gaps.Count > 5 ? " and " + (gaps.Count - 5) + " more" : "") : "") + ".");
            sb.AppendLine();
            foreach (var p in Peaks(records))
            {
                sb.AppendLine(When(p.Record.Time, (to - from).TotalHours > 20 ? "ddd" : null) + "  " + p.Title);
                foreach (var a in Notable(p.Record, 4)) sb.AppendLine("      " + AppLine(a));
            }
            sb.AppendLine();
            sb.AppendLine("Apps over the whole time (average, highest):");
            foreach (var s in Combine(records).Values.OrderByDescending(s => s.Cpu + s.Gpu / 2 + s.MemMb / 4096).Take(10))
            {
                var parts = new List<string> { "processor " + Pct(s.Cpu) + ", up to " + Pct(s.PeakCpu) };
                if (s.PeakGpu >= 1) parts.Add("graphics " + Pct(s.Gpu) + ", up to " + Pct(s.PeakGpu) + (s.Card.Length > 0 ? " on " + s.Card : ""));
                parts.Add("memory up to " + Gb(s.PeakMemMb));
                if (s.PeakNet >= 1) parts.Add("network " + Mbps(s.Net) + ", up to " + Mbps(s.PeakNet));
                sb.AppendLine("   " + s.Name + ": " + string.Join("; ", parts));
            }
            return sb.ToString();
        }

        /// <summary>Stretches of over a minute with no record (the PC slept, was off, or the recorder was off).</summary>
        public static List<Tuple<DateTime, DateTime>> Gaps(IList<ResourceRecord> records, DateTime from, DateTime to)
        {
            var list = new List<Tuple<DateTime, DateTime>>();
            DateTime last = from;
            foreach (var r in records)
            {
                if ((r.Time - last).TotalSeconds > 60) list.Add(Tuple.Create(last, r.Time));
                last = r.Time;
            }
            if ((to - last).TotalSeconds > 60 && to <= DateTime.Now.AddSeconds(1)) list.Add(Tuple.Create(last, to));
            return list;
        }

        /// <summary>A day of made-up records for the demo and the screenshots (never read from the PC): a game run on the 3070 and a browser tab storm.</summary>
        public static List<ResourceRecord> Demo(DateTime to, TimeSpan length)
        {
            var list = new List<ResourceRecord>();
            var rnd = new Random(7);
            DateTime from = to - length;
            for (DateTime t = from; t <= to; t = t.AddSeconds(ResourceRecorder.EverySeconds))
            {
                double h = (t - from).TotalHours / Math.Max(0.01, length.TotalHours);   // 0..1 across the range
                bool storm = h > 0.18 && h < 0.30, game = h > 0.62 && h < 0.74, render = h > 0.40 && h < 0.52;
                double n = rnd.NextDouble();
                var r = new ResourceRecord { Time = t, MemTotalMb = 129024 };
                double browserCpu = storm ? 38 + 14 * n : 1.5 + n, browserMem = storm ? 30000 + 38000 * (h - 0.18) / 0.12 : 9000;
                var apps = new List<AppRecord>
                {
                    new AppRecord { Key = "chrome", Name = "Chrome", Cpu = browserCpu, MemMb = (long)browserMem, Procs = storm ? 221 : 34, NetDown = storm ? 180 + 90 * n : 3 + 4 * n, NetUp = storm ? 12 : 0.6 },
                    new AppRecord { Key = "claude", Name = "Claude", Cpu = 2 + 2 * n, MemMb = 2400, Procs = 18, NetDown = 1.4 * n, NetUp = 0.8 * n, Gpu = 2, Card = "Radeon Graphics" },
                    new AppRecord { Key = "svchost", Name = "Windows services", Cpu = 1.2 + n, MemMb = 3100, Procs = 96 },
                    new AppRecord { Key = "dwm", Name = "Desktop Window Manager", Cpu = 0.6, Gpu = 6, Card = "RTX 5090", MemMb = 420, Procs = 1 },
                };
                if (game) apps.Add(new AppRecord { Key = "unrealeditor", Name = "Unreal Editor", Cpu = 9 + 3 * n, Gpu = 96 + 3 * n, Card = "RTX 3070", MemMb = 14000, VramMb = 6900, Procs = 1 });
                if (render) apps.Add(new AppRecord { Key = "python", Name = "Python", Cpu = 3 + n, Gpu = 92 + 6 * n, Card = "RTX 5090", MemMb = 21000, VramMb = 28000, Procs = 3 });
                r.NetDown = apps.Sum(a => a.NetDown) + 1.5; r.NetUp = apps.Sum(a => a.NetUp) + 0.4;
                r.Apps = apps.OrderByDescending(a => a.Cpu).ToList();
                r.Cpu = Math.Min(100, apps.Sum(a => a.Cpu) + 6 + 2 * n);
                r.MemUsedMb = (long)(apps.Sum(a => a.MemMb) + 18000);
                double w5090 = render ? 560 + 30 * n : 38 + 6 * n, w3070 = game ? 205 + 12 * n : 14 + 2 * n;
                r.Gpus.Add(new GpuRecord { Name = "NVIDIA GeForce RTX 5090", Watts = w5090, MaxWatts = w5090 + (render ? 25 * rnd.NextDouble() : 3), Util = render ? 97 : 4 });
                r.Gpus.Add(new GpuRecord { Name = "NVIDIA GeForce RTX 3070", Watts = w3070, MaxWatts = w3070 + (game ? 10 * rnd.NextDouble() : 1), Util = game ? 98 : 2 });
                r.Gpus.Add(new GpuRecord { Name = "AMD Radeon(TM) Graphics", Util = 3 });
                list.Add(r);
            }
            return list;
        }
    }
}
