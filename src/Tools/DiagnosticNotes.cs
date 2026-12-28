using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using TweakBench.Core;

namespace TweakBench.Tools
{
    /// <summary>
    /// What the person told the diagnostic: causes they checked and ruled out, and past events they can explain ("that was a power cut").
    /// Also the power mode from before the diagnostic changed it. Kept in data\diagnostics.json and ignored on any other PC, because
    /// Export configuration carries the data folder.
    /// </summary>
    public sealed class DiagNotes
    {
        /// <summary>Answers older than this are forgotten: a cable checked half a year ago says little.</summary>
        public static readonly TimeSpan KeepFor = TimeSpan.FromDays(60);

        public sealed class Entry
        {
            /// <summary>"check id/cause id" for a ruled-out cause, or the check id for explained events.</summary>
            public string Key = "";
            /// <summary>When it was ticked, or the newest event an explanation covers (round-trip format, local time).</summary>
            public string At = "";
        }

        public sealed class FileData
        {
            public int Schema = 1;
            public string Pc = "";
            public List<Entry> RuledOut = new List<Entry>();
            public List<Entry> Explained = new List<Entry>();
            /// <summary>The power mode before "Switch to Best performance", or "".</summary>
            public string PowerModeBefore = "";
            /// <summary>Each graphics card's last benchmark on this PC.</summary>
            public List<GpuScore> Scores = new List<GpuScore>();
        }

        readonly string file, pc;
        FileData data = new FileData();

        DiagNotes(string file, string pc) { this.file = file; this.pc = pc; data.Pc = pc; }

        public static string DefaultFile { get { return Path.Combine(Paths.Data, "diagnostics.json"); } }

        /// <summary>Missing, unreadable or another PC's file: nothing noted.</summary>
        public static DiagNotes Load(string file = null, string pc = null)
        {
            var n = new DiagNotes(file ?? DefaultFile, pc ?? Environment.MachineName);
            try
            {
                string text = AtomicFile.ReadAllTextOrNull(n.file);
                var d = text == null ? null : Json.Deserialize<FileData>(text);
                if (d == null || d.Schema != 1 || !string.Equals(d.Pc, n.pc, StringComparison.OrdinalIgnoreCase)) return n;
                d.RuledOut = Clean(d.RuledOut); d.Explained = Clean(d.Explained);
                d.PowerModeBefore = d.PowerModeBefore ?? "";
                d.Scores = (d.Scores ?? new List<GpuScore>()).Where(x => x != null && !string.IsNullOrEmpty(x.Card)).ToList();
                n.data = d;
            }
            catch (Exception) { }
            return n;
        }

        static List<Entry> Clean(List<Entry> list) { return (list ?? new List<Entry>()).Where(e => e != null && !string.IsNullOrEmpty(e.Key) && Parse(e.At).HasValue).ToList(); }

        static DateTime? Parse(string s)
        {
            DateTime t;
            return DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out t) ? DateTime.SpecifyKind(t, DateTimeKind.Unspecified) : (DateTime?)null;
        }

        static string Format(DateTime t) { return DateTime.SpecifyKind(t, DateTimeKind.Unspecified).ToString("o", CultureInfo.InvariantCulture); }

        static void Put(List<Entry> list, string key, DateTime? at)
        {
            list.RemoveAll(e => e.Key == key);
            if (at.HasValue) list.Add(new Entry { Key = key, At = Format(at.Value) });
        }

        public DateTime? RuledOutAt(string check, string cause, DateTime now)
        {
            var e = data.RuledOut.FirstOrDefault(x => x.Key == check + "/" + cause);
            var at = e == null ? null : Parse(e.At);
            return at.HasValue && now - at.Value < KeepFor ? at : null;
        }

        public void SetRuledOut(string check, string cause, bool value, DateTime now) { Put(data.RuledOut, check + "/" + cause, value ? now : (DateTime?)null); }

        /// <summary>A check that came back good starts fresh: what was ruled out then says nothing about the next fault.</summary>
        public bool Forget(string check) { return data.RuledOut.RemoveAll(e => e.Key.StartsWith(check + "/", StringComparison.Ordinal)) > 0; }

        /// <summary>True when the person explained this kind of event and nothing newer has happened.</summary>
        public bool IsExplained(string check, DateTime? newest)
        {
            var e = data.Explained.FirstOrDefault(x => x.Key == check);
            var through = e == null ? null : Parse(e.At);
            return newest.HasValue && through.HasValue && DateTime.SpecifyKind(newest.Value, DateTimeKind.Unspecified) <= through.Value.AddSeconds(1);
        }

        public void SetExplained(string check, DateTime? newest) { Put(data.Explained, check, newest); }

        public GpuScore Score(string card) { return data.Scores.FirstOrDefault(s => s.Card == card); }

        /// <summary>Keeps this run's benchmarks for the next comparison.</summary>
        public void SetScores(IEnumerable<GpuScore> scores)
        {
            foreach (var s in scores) { data.Scores.RemoveAll(x => x.Card == s.Card); data.Scores.Add(s); }
        }

        public Guid? PowerModeBefore
        {
            get { Guid g; return Guid.TryParse(data.PowerModeBefore, out g) ? g : (Guid?)null; }
            set { data.PowerModeBefore = value.HasValue ? value.Value.ToString() : ""; }
        }

        public void Save() { AtomicFile.WriteAllText(file, Json.SerializeIndented(data)); }
    }
}
