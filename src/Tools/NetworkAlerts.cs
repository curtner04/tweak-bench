using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using TweakBench.Core;

namespace TweakBench.Tools
{
    /// <summary>Which notifications the drop monitor shows (alerts.json next to its logs, so the monitor sees changes without a restart).</summary>
    public sealed class AlertSettings
    {
        /// <summary>A notification when the internet has been down for <see cref="MinDropSeconds"/>, and when it is back.</summary>
        public bool Drops;
        /// <summary>A notification for patterns: repeated drops, frequent blips, a drop right after heavy activity.</summary>
        public bool Patterns;
        public int MinDropSeconds = 10;

        public static string File { get { return Path.Combine(NetMonitorLog.Folder, "alerts.json"); } }

        public static AlertSettings Read()
        {
            try
            {
                string text = AtomicFile.ReadAllTextOrNull(File);
                var s = text == null ? null : Json.Deserialize<AlertSettings>(text);
                if (s != null) { s.MinDropSeconds = Math.Max(3, Math.Min(300, s.MinDropSeconds)); return s; }
            }
            catch (Exception) { }
            return new AlertSettings();
        }

        public void Save()
        {
            Directory.CreateDirectory(NetMonitorLog.Folder);
            AtomicFile.WriteAllText(File, Json.Serialize(this));
        }
    }

    public sealed class NetAlert
    {
        public string Kind = "", Title = "", Text = "";
        public override string ToString() { return Title + ": " + Text; }
    }

    /// <summary>
    /// Decides when the monitor notifies (pure; unit-tested). Drop alerts: one when the internet has been down for the set time, one when it is
    /// back. If the connection keeps flapping (4 drop alerts in 10 minutes), drop alerts pause for 30 minutes and one "keeps dropping"
    /// alert says so. Pattern alerts (3+ drops in an hour, 20+ blips in an hour, a drop right after heavy activity) come at most every 2 hours each.
    /// </summary>
    public sealed class AlertPolicy
    {
        public static readonly TimeSpan PatternGap = TimeSpan.FromHours(2), FlapWindow = TimeSpan.FromMinutes(10), FlapPause = TimeSpan.FromMinutes(30);
        public const int FlapCount = 4, DropsPerHour = 3, BlipsPerHour = 20;

        readonly Dictionary<string, DateTime> lastPattern = new Dictionary<string, DateTime>();
        readonly List<DateTime> dropAlerts = new List<DateTime>();
        DateTime pausedUntil = DateTime.MinValue;
        DateTime? announcedStart;

        /// <param name="state">The monitor's state ("drop" while the internet is down).</param>
        /// <param name="since">When the current drop started.</param>
        /// <param name="finished">Drops and other events that just finished.</param>
        /// <param name="lastHourDrops">Drops that started in the last hour (including the finished ones).</param>
        /// <param name="lastHourBlips">Short blips in the last hour.</param>
        public List<NetAlert> Step(DateTime now, string state, DateTime? since, List<NetDrop> finished, List<NetDrop> lastHourDrops, int lastHourBlips, AlertSettings s)
        {
            var list = new List<NetAlert>();
            finished = finished ?? new List<NetDrop>();
            if (s.Drops)
            {
                dropAlerts.RemoveAll(t => t < now - FlapWindow);
                bool paused = now < pausedUntil;
                if (state == "drop" && since.HasValue && announcedStart != since && now - since.Value >= TimeSpan.FromSeconds(s.MinDropSeconds))
                {
                    announcedStart = since;
                    if (!paused) list.Add(DropAlert(new NetAlert { Kind = "down", Title = "Internet connection down", Text = "No answer from the internet since " + since.Value.ToString("T", CultureInfo.CurrentCulture) + ". Tweak Bench is logging where it stopped." }, now));
                }
                foreach (var d in finished.Where(d => d.Kind == NetDrop.KindDrop && d.Seconds >= s.MinDropSeconds))
                {
                    if (!paused && now >= pausedUntil)
                        list.Add(DropAlert(new NetAlert { Kind = "back", Title = "Back online", Text = "The connection was down for " + Dur(d.Seconds) + ": " + NetMonitorReport.CauseTitle(d.Cause, d.Wireless).ToLowerInvariant() + "." }, now));
                    if (announcedStart == d.Start) announcedStart = null;
                }
                if (dropAlerts.Count >= FlapCount && now >= pausedUntil)
                {
                    pausedUntil = now + FlapPause;
                    dropAlerts.Clear();
                    list.Add(new NetAlert { Kind = "flapping", Title = "Connection keeps dropping", Text = "Several drops in the last few minutes. Drop notifications pause for 30 minutes; the monitor keeps logging every drop." });
                }
            }
            if (s.Patterns)
            {
                var drops = (lastHourDrops ?? new List<NetDrop>()).Where(d => d.Kind == NetDrop.KindDrop).ToList();
                if (drops.Count >= DropsPerHour && Due("drops", now))
                {
                    var main = drops.GroupBy(d => d.Cause).OrderByDescending(g => g.Count()).First();
                    list.Add(Pattern("drops", now, drops.Count + " drops in the last hour", "Mostly: " + NetMonitorReport.CauseTitle(main.Key, main.First().Wireless).ToLowerInvariant() + ". The drop report on Network health says what to do."));
                }
                if (lastHourBlips >= BlipsPerHour && Due("blips", now))
                    list.Add(Pattern("blips", now, "Frequent short blips", lastHourBlips + " losses of 1 or 2 seconds in the last hour. Calls and games will stutter."));
                var spike = finished.FirstOrDefault(d => d.Kind == NetDrop.KindDrop && d.Activity != null && d.Activity.Spike);
                if (spike != null && Due("spike", now))
                    list.Add(Pattern("spike", now, "Drop after heavy network activity", NetActivity.Describe(spike.Activity)));
            }
            return list;
        }

        NetAlert DropAlert(NetAlert a, DateTime now) { dropAlerts.Add(now); return a; }

        bool Due(string kind, DateTime now)
        {
            DateTime last;
            return !lastPattern.TryGetValue(kind, out last) || now - last >= PatternGap;
        }

        NetAlert Pattern(string kind, DateTime now, string title, string text)
        {
            lastPattern[kind] = now;
            return new NetAlert { Kind = kind, Title = title, Text = text };
        }

        static string Dur(double seconds) { return EventAnalyzer.Duration(TimeSpan.FromSeconds(Math.Max(1, Math.Round(seconds)))); }
    }

    /// <summary>
    /// Shows a Windows notification without WinRT: a tray icon's balloon, which Windows 10 and 11 show as a normal notification
    /// (named after this exe). The icon is removed again after <see cref="ShowSeconds"/>. Works from the windowless monitor.
    /// </summary>
    public sealed class TrayNotifier : IDisposable
    {
        public const int ShowSeconds = 10;
        const int NimAdd = 0, NimModify = 1, NimDelete = 2;
        const int NifMessage = 1, NifIcon = 2, NifTip = 4, NifInfo = 0x10;
        const int NiifInfo = 1, NiifWarning = 2;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        internal struct NotifyIconData
        {
            public int cbSize;
            public IntPtr hWnd;
            public int uID, uFlags, uCallbackMessage;
            public IntPtr hIcon;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string szTip;
            public int dwState, dwStateMask;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string szInfo;
            public int uTimeoutOrVersion;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string szInfoTitle;
            public int dwInfoFlags;
            public Guid guidItem;
            public IntPtr hBalloonIcon;
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)] internal static extern bool Shell_NotifyIcon(int message, ref NotifyIconData data);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern IntPtr CreateWindowEx(int exStyle, string className, string name, int style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);
        [DllImport("user32.dll")] static extern bool DestroyWindow(IntPtr hwnd);
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern int ExtractIconEx(string file, int index, IntPtr[] large, IntPtr[] small, int count);
        [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr icon);
        [DllImport("user32.dll")] static extern IntPtr LoadIcon(IntPtr instance, IntPtr name);

        IntPtr hwnd, icon;
        bool added, ownIcon;
        DateTime removeAt = DateTime.MaxValue;

        public string LastError { get; private set; }

        /// <summary>Shows one notification. Returns false (with <see cref="LastError"/>) when Windows refused it.</summary>
        public bool Show(string title, string text, bool warning)
        {
            try
            {
                if (hwnd == IntPtr.Zero) hwnd = CreateWindowEx(0, "STATIC", "Tweak Bench notifier", 0, 0, 0, 0, 0, new IntPtr(-3), IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
                if (hwnd == IntPtr.Zero) { LastError = "no window (" + Marshal.GetLastWin32Error() + ")"; return false; }
                if (icon == IntPtr.Zero)
                {
                    var small = new IntPtr[1];
                    try { if (ExtractIconEx(System.Diagnostics.Process.GetCurrentProcess().MainModule.FileName, 0, null, small, 1) > 0) { icon = small[0]; ownIcon = true; } } catch (Exception) { }
                    if (icon == IntPtr.Zero) icon = LoadIcon(IntPtr.Zero, new IntPtr(32516));   // IDI_INFORMATION
                }
                var d = Data();
                d.uFlags = NifIcon | NifTip;
                d.szTip = "Tweak Bench network monitor";
                if (!added) { added = Shell_NotifyIcon(NimAdd, ref d); if (!added) { LastError = "Windows did not add the notification icon"; return false; } }
                d.uFlags = NifInfo | NifIcon | NifTip;
                d.szInfoTitle = Cut(title, 63);
                d.szInfo = Cut(text, 255);
                d.dwInfoFlags = warning ? NiifWarning : NiifInfo;
                bool ok = Shell_NotifyIcon(NimModify, ref d);
                if (!ok) LastError = "Windows refused the notification";
                removeAt = DateTime.Now.AddSeconds(ShowSeconds);
                return ok;
            }
            catch (Exception ex) { LastError = ex.Message; return false; }
        }

        /// <summary>Call now and then: removes the tray icon once the notification has had its time.</summary>
        public void Tick() { if (added && DateTime.Now >= removeAt) Remove(); }

        void Remove()
        {
            if (!added) return;
            var d = Data();
            try { Shell_NotifyIcon(NimDelete, ref d); } catch (Exception) { }
            added = false;
            removeAt = DateTime.MaxValue;
        }

        NotifyIconData Data()
        {
            return new NotifyIconData { cbSize = Marshal.SizeOf(typeof(NotifyIconData)), hWnd = hwnd, uID = 1, hIcon = icon, szTip = "", szInfo = "", szInfoTitle = "" };
        }

        static string Cut(string s, int max) { s = s ?? ""; return s.Length <= max ? s : s.Substring(0, max - 1) + "…"; }

        public void Dispose()
        {
            Remove();
            if (hwnd != IntPtr.Zero) { try { DestroyWindow(hwnd); } catch (Exception) { } hwnd = IntPtr.Zero; }
            if (ownIcon && icon != IntPtr.Zero) { try { DestroyIcon(icon); } catch (Exception) { } }
            icon = IntPtr.Zero;
        }
    }
}
