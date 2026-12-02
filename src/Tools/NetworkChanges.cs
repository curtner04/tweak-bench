using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;
using TweakBench.Core;

namespace TweakBench.Tools
{
    /// <summary>A change the user made to the network ("New router", "Turned on passthrough"), to compare drops before and after it.</summary>
    public sealed class NetMark
    {
        public string TimeText = "", Text = "";
        /// <summary>A fresh start: the drop report and the drop counts begin here, so drops from before the change stop distracting. Nothing is deleted.</summary>
        public bool Fresh;
        [ScriptIgnore] public DateTime Time { get { return NetMonitorLog.ParseTime(TimeText); } set { TimeText = NetMonitorLog.Stamp(value); } }
    }

    /// <summary>The marks file (marks.jsonl next to the monitor's logs). Never throws on read.</summary>
    public static class NetMarks
    {
        public static string File { get { return Path.Combine(NetMonitorLog.Folder, "marks.jsonl"); } }
        static readonly Encoding Utf8 = new UTF8Encoding(false);

        public static List<NetMark> Read()
        {
            var list = new List<NetMark>();
            try
            {
                string text = AtomicFile.ReadAllTextOrNull(File);
                if (text == null) return list;
                foreach (string line in text.Split('\n'))
                {
                    if (string.IsNullOrWhiteSpace(line)) continue;
                    try { var m = Json.Deserialize<NetMark>(line); if (m != null && m.Time != DateTime.MinValue) list.Add(m); }
                    catch (Exception) { }
                }
            }
            catch (Exception) { }
            return list.OrderBy(m => m.Time).ToList();
        }

        public static NetMark Add(DateTime time, string text, bool fresh = false)
        {
            text = (text ?? "").Trim();
            if (text.Length == 0) text = fresh ? NetFresh.DefaultText : "Change";
            if (text.Length > 80) text = text.Substring(0, 80);
            var mark = new NetMark { Time = time, Text = text, Fresh = fresh };
            var all = Read();
            all.Add(mark);
            Write(all);
            return mark;
        }

        public static void Remove(NetMark mark)
        {
            var all = Read();
            all.RemoveAll(m => m.TimeText == mark.TimeText && m.Text == mark.Text && m.Fresh == mark.Fresh);
            Write(all);
        }

        static void Write(List<NetMark> marks)
        {
            Directory.CreateDirectory(NetMonitorLog.Folder);
            AtomicFile.WriteAllText(File, string.Concat(marks.OrderBy(m => m.Time).Select(m => Json.Serialize(m) + "\n")));
        }
    }

    /// <summary>Numbers for one stretch of monitoring, normalised per hour so stretches of different lengths compare.</summary>
    public sealed class NetPeriod
    {
        public DateTime From, To;
        public double MonitoredSeconds;
        public int Drops, Blips, Slow;
        public double DownSeconds;
        public double TypicalMs = double.NaN;

        public double Hours { get { return MonitoredSeconds / 3600; } }
        public double DropsPerDay { get { return MonitoredSeconds <= 0 ? 0 : Drops * 86400 / MonitoredSeconds; } }
        public double BlipsPerHour { get { return MonitoredSeconds <= 0 ? 0 : Blips * 3600 / MonitoredSeconds; } }
        public double OnlinePct { get { return MonitoredSeconds <= 0 ? 0 : 100 * Math.Max(0, MonitoredSeconds - DownSeconds) / MonitoredSeconds; } }

        public static NetPeriod Measure(List<NetDrop> all, List<NetMinute> minutes, DateTime from, DateTime to)
        {
            var p = new NetPeriod { From = from, To = to };
            var mins = minutes.Where(m => m.Time >= from && m.Time < to).ToList();
            p.MonitoredSeconds = mins.Sum(m => (double)m.Samples);
            p.Blips = mins.Sum(m => m.Blips);
            var avgs = mins.Where(m => m.InternetOk > 0 && m.InternetAvg > 0).Select(m => m.InternetAvg).ToList();
            if (avgs.Count > 0) p.TypicalMs = NetProbe.Percentile(avgs, 50);
            var inside = all.Where(d => d.Start >= from && d.Start < to).ToList();
            p.Drops = inside.Count(d => d.Kind == NetDrop.KindDrop);
            p.DownSeconds = inside.Where(d => d.Kind == NetDrop.KindDrop).Sum(d => d.Seconds);
            p.Slow = inside.Count(d => d.Kind == NetDrop.KindSlow);
            return p;
        }
    }

    /// <summary>Before-and-after comparisons around the user's marks (pure; unit-tested).</summary>
    public static class NetCompare
    {
        public const string Area = "Before and after";
        /// <summary>Less monitoring than this on either side and the comparison says it is too early to tell.</summary>
        public const double MinHours = 1;

        /// <summary>
        /// The stretch after a mark runs to the next mark (or now). The stretch before is as long, at least a day, and stops at the previous mark,
        /// so each comparison is about one change.
        /// </summary>
        public static DiagCheck Compare(NetMark mark, List<NetMark> marks, List<NetDrop> all, List<NetMinute> minutes, DateTime now)
        {
            var ordered = marks.OrderBy(m => m.Time).ToList();
            var next = ordered.FirstOrDefault(m => m.Time > mark.Time);
            var prev = ordered.LastOrDefault(m => m.Time < mark.Time);
            DateTime afterEnd = next != null ? next.Time : now;
            TimeSpan length = afterEnd - mark.Time;
            if (length < TimeSpan.FromDays(1)) length = TimeSpan.FromDays(1);
            DateTime beforeStart = mark.Time - length;
            if (prev != null && prev.Time > beforeStart) beforeStart = prev.Time;
            var before = NetPeriod.Measure(all, minutes, beforeStart, mark.Time);
            var after = NetPeriod.Measure(all, minutes, mark.Time, afterEnd);
            return Judge(mark, before, after);
        }

        public static DiagCheck Judge(NetMark mark, NetPeriod before, NetPeriod after)
        {
            var c = new DiagCheck(Area, "\"" + mark.Text + "\" (" + mark.Time.ToString("ddd d MMM ", CultureInfo.CurrentCulture) + mark.Time.ToString("t", CultureInfo.CurrentCulture) + ")");
            c.Details.Add("Before: " + Describe(before));
            c.Details.Add("After: " + Describe(after));
            if (before.Hours < MinHours) return c.Set(CheckStatus.Info, "Not enough monitoring before this change to compare (" + Hours(before.Hours) + ").");
            if (after.Hours < MinHours) return c.Set(CheckStatus.Info, "Too early to tell: " + Hours(after.Hours) + " of monitoring since the change. Give it at least an hour, ideally a day of normal use.");

            var parts = new List<string>();
            int better = 0, worse = 0;
            Rate("drops", before.DropsPerDay, after.DropsPerDay, " a day", 0.5, parts, ref better, ref worse);
            Rate("blips", before.BlipsPerHour, after.BlipsPerHour, " an hour", 0.5, parts, ref better, ref worse);
            if (!double.IsNaN(before.TypicalMs) && !double.IsNaN(after.TypicalMs) && Math.Abs(after.TypicalMs - before.TypicalMs) >= Math.Max(5, before.TypicalMs * 0.25))
            {
                bool faster = after.TypicalMs < before.TypicalMs;
                parts.Add("answers " + (faster ? "faster" : "slower") + " (" + NetProbe.Ms(before.TypicalMs) + " → " + NetProbe.Ms(after.TypicalMs) + ")");
                if (faster) better++; else worse++;
            }
            string tail = after.Hours < 12 ? " Early days: " + Hours(after.Hours) + " monitored since, so keep an eye on it." : "";
            if (parts.Count == 0) return c.Set(CheckStatus.Info, "No clear difference yet." + tail);
            string text = char.ToUpper(parts[0][0]) + parts[0].Substring(1) + (parts.Count > 1 ? "; " + string.Join("; ", parts.Skip(1)) : "") + ".";
            if (worse == 0) return c.Set(CheckStatus.Good, "Better since this change. " + text + tail);
            if (better == 0) return c.Set(CheckStatus.Warning, "Worse since this change. " + text + tail);
            return c.Set(CheckStatus.Info, "Mixed. " + text + tail);
        }

        static void Rate(string what, double before, double after, string unit, double minDiff, List<string> parts, ref int better, ref int worse)
        {
            if (Math.Abs(after - before) < minDiff) return;
            if (after < before * 0.67) { parts.Add("fewer " + what + " (" + Num(before) + " → " + Num(after) + unit + ")"); better++; }
            else if (after > before * 1.5) { parts.Add("more " + what + " (" + Num(before) + " → " + Num(after) + unit + ")"); worse++; }
        }

        static string Describe(NetPeriod p)
        {
            if (p.MonitoredSeconds <= 0) return "not monitored";
            var s = Hours(p.Hours) + " monitored, " + p.Drops + " drop(s) (" + Num(p.DropsPerDay) + " a day), " + p.Blips + " blip(s) (" + Num(p.BlipsPerHour) + " an hour), online " + p.OnlinePct.ToString("0.00", CultureInfo.InvariantCulture) + "%";
            if (!double.IsNaN(p.TypicalMs)) s += ", internet typically " + NetProbe.Ms(p.TypicalMs);
            return s;
        }

        static string Num(double v) { return v.ToString(v < 10 ? "0.#" : "0", CultureInfo.CurrentCulture); }

        static string Hours(double h) { return h < 1 ? Math.Round(h * 60) + " minutes" : h < 48 ? h.ToString("0.#", CultureInfo.CurrentCulture) + " hours" : (h / 24).ToString("0.#", CultureInfo.CurrentCulture) + " days"; }

        /// <summary>Reads the marks and enough of the monitor's logs around them, and compares the most recent ones. Inserted after the report's overview.</summary>
        public static List<DiagCheck> FromLogs(DateTime now)
        {
            var marks = NetMarks.Read();
            if (marks.Count == 0) return new List<DiagCheck>();
            DateTime earliest = marks.Where(m => m.Time <= now).OrderByDescending(m => m.Time).Take(3).Select(m => m.Time).DefaultIfEmpty(now).Min();
            DateTime from = earliest.AddDays(-NetMonitorLog.KeepMinuteDays);
            return Recent(marks, NetMonitorLog.ReadDrops(from), NetMonitorLog.ReadMinutes(from), now);
        }

        /// <summary>Puts the comparisons right after the report's first check (the overview).</summary>
        public static void AddTo(DiagReport r, List<DiagCheck> comparisons)
        {
            if (comparisons == null || comparisons.Count == 0) return;
            r.Checks.InsertRange(Math.Min(1, r.Checks.Count), comparisons);
        }

        /// <summary>Comparisons for the most recent marks (newest first), for the drop report.</summary>
        public static List<DiagCheck> Recent(List<NetMark> marks, List<NetDrop> all, List<NetMinute> minutes, DateTime now, int max = 3)
        {
            return marks.Where(m => m.Time <= now && m.Time >= now.AddDays(-NetMonitorLog.KeepMinuteDays)).OrderByDescending(m => m.Time).Take(max)
                .Select(m => Compare(m, marks, all, minutes, now)).ToList();
        }
    }

    /// <summary>
    /// "Start fresh": after a change, the drop report, its charts and the drop counts only cover the time since the latest fresh start.
    /// The fresh start is also a marked change, so the before-and-after comparison (which reads the whole log) still shows whether it helped.
    /// Nothing is deleted; showing earlier drops again is one switch (pure apart from the logs; unit-tested).
    /// </summary>
    public static class NetFresh
    {
        public const string DefaultText = "Started fresh";

        /// <summary>The latest fresh start at or before now, or null.</summary>
        public static NetMark Latest(List<NetMark> marks, DateTime now)
        {
            return (marks ?? new List<NetMark>()).Where(m => m.Fresh && m.Time <= now).OrderBy(m => m.Time).LastOrDefault();
        }

        /// <summary>Where counting starts: the later of the range's start and the latest fresh start.</summary>
        public static DateTime Start(NetMark fresh, DateTime from)
        {
            return fresh != null && fresh.Time > from ? fresh.Time : from;
        }

        /// <summary>The drops (and slow spells, DNS failures) from <paramref name="start"/> on.</summary>
        public static List<NetDrop> Drops(List<NetDrop> all, DateTime start) { return all.Where(d => d.Start >= start).ToList(); }

        /// <summary>The minutes from <paramref name="start"/> on (the minute the fresh start falls in is left out, so its blips count as before).</summary>
        public static List<NetMinute> Minutes(List<NetMinute> minutes, DateTime start) { return minutes.Where(m => m.Time >= start).ToList(); }

        /// <summary>
        /// The note that goes right after the report's overview: what the fresh start hides (or, when earlier drops are shown, that they are).
        /// Null when there is no fresh start inside the range.
        /// </summary>
        public static DiagCheck Note(NetMark fresh, List<NetDrop> all, List<NetMinute> minutes, DateTime from, bool showingEarlier)
        {
            if (fresh == null || fresh.Time <= from) return null;
            var earlierDrops = all.Where(d => d.Start < fresh.Time).ToList();
            int drops = earlierDrops.Count(d => d.Kind == NetDrop.KindDrop);
            int others = earlierDrops.Count - drops;
            int blips = minutes.Where(m => m.Time < fresh.Time).Sum(m => m.Blips);
            string when = When(fresh.Time);
            var c = new DiagCheck(NetMonitorReport.Area, "Started fresh");
            string what = fresh.Text == DefaultText ? "" : " (\"" + fresh.Text + "\")";
            string hidden = drops + (drops == 1 ? " drop" : " drops") + ", " + blips + (blips == 1 ? " blip" : " blips")
                + (others > 0 ? " and " + others + " slow spell(s) or DNS failure(s)" : "");
            if (showingEarlier)
            {
                c.Set(CheckStatus.Info, "You started fresh " + when + what + ". Earlier drops are shown too: " + hidden + " from before it are included in this report.");
                c.Details.Add("Press Hide earlier drops to count only from the fresh start again.");
            }
            else
            {
                c.Set(CheckStatus.Info, "Counting from your fresh start " + when + what + ". " + (drops + blips + others == 0 ? "Nothing was recorded before it in this time range." : hidden + " from before it are left out of this report. Nothing was deleted."));
                c.Details.Add("Press Show earlier drops to include them again. The before-and-after comparison below still uses the whole log.");
            }
            return c;
        }

        /// <summary>Puts the note right after the report's first check (the overview).</summary>
        public static void AddTo(DiagReport r, DiagCheck note)
        {
            if (note == null) return;
            r.Checks.Insert(Math.Min(1, r.Checks.Count), note);
        }

        /// <summary>The drop report with the fresh start applied: the report, the drops and minutes it covers, and where it starts.</summary>
        /// <paramref name="comparisons"/> are the before-and-after checks (NetCompare.FromLogs reads further back than the range for them).
        public static DiagReport Report(List<NetDrop> all, List<NetMinute> minutes, List<NetMark> marks, List<DiagCheck> comparisons, DateTime from, DateTime now, bool showEarlier,
            out List<NetDrop> shownDrops, out List<NetMinute> shownMinutes, out DateTime start)
        {
            var fresh = Latest(marks, now);
            start = showEarlier ? from : Start(fresh, from);
            shownDrops = Drops(all, start);
            shownMinutes = Minutes(minutes, start);
            var r = NetMonitorReport.Build(shownDrops, shownMinutes, start, now);
            NetCompare.AddTo(r, comparisons);
            AddTo(r, Note(fresh, all, minutes, from, showEarlier));
            return r;
        }

        public static string When(DateTime t)
        {
            return t.Date == DateTime.Today ? "today at " + t.ToString("t", CultureInfo.CurrentCulture)
                : t.ToString("ddd d MMM ", CultureInfo.CurrentCulture) + t.ToString("t", CultureInfo.CurrentCulture);
        }
    }
}
