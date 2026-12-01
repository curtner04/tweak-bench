using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using TweakBench.Core;

namespace TweakBench.Tools
{
    /// <summary>
    /// Problems on the Event viewer's "What matters" tab that the user acknowledged: the card stays but shrinks to its title line.
    /// An acknowledgement covers the problem up to its newest event at the time; if the same problem happens again after that,
    /// the card opens again. Kept in data\event-acks.json, so it survives restarts and travels with Export configuration.
    /// </summary>
    public sealed class EventAcks
    {
        /// <summary>Acknowledgements older than this are dropped when saving (the longest range the viewer reads is 30 days).</summary>
        public static readonly TimeSpan KeepFor = TimeSpan.FromDays(60);

        public sealed class Entry
        {
            public string Key = "";
            /// <summary>The newest event the acknowledgement covers, round-trip format ("o"), local time.</summary>
            public string Through = "";
            /// <summary>When the user pressed Acknowledge, round-trip format.</summary>
            public string At = "";
        }

        public sealed class FileData
        {
            public int Schema = 1;
            public List<Entry> Acks = new List<Entry>();
        }

        readonly Dictionary<string, Entry> acks = new Dictionary<string, Entry>(StringComparer.Ordinal);
        readonly string file;

        public EventAcks(string file = null) { this.file = file ?? DefaultFile; }

        public static string DefaultFile { get { return Path.Combine(Paths.Data, "event-acks.json"); } }

        public int Count { get { return acks.Count; } }

        // "(112 times)", "(3 tries)", "(5)": the count changes as events come in, so it is not part of the problem's identity.
        static readonly Regex CountSuffix = new Regex(@"\s*\(\s*[\d,.   ]+(\s+(times?|tries|try))?\s*\)\s*$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

        /// <summary>The same problem gets the same key on every read and for every time range: its kind and its title without the count.</summary>
        public static string Key(Incident inc)
        {
            string title = CountSuffix.Replace(inc.Title ?? "", "").Trim();
            return (inc.Kind ?? "") + "|" + title;
        }

        static DateTime Newest(Incident inc) { return inc.LastTime ?? inc.Time; }

        static DateTime? ParseTime(string s)
        {
            DateTime t;
            return DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out t) ? t : (DateTime?)null;
        }

        static string Format(DateTime t) { return DateTime.SpecifyKind(t, DateTimeKind.Unspecified).ToString("o", CultureInfo.InvariantCulture); }

        public bool IsAcknowledged(Incident inc)
        {
            Entry e;
            if (inc == null || !acks.TryGetValue(Key(inc), out e)) return false;
            var through = ParseTime(e.Through);
            // Whole seconds: event times read again later can differ below a second.
            return through.HasValue && Newest(inc) <= through.Value.AddSeconds(1);
        }

        public void Acknowledge(Incident inc, DateTime? now = null)
        {
            if (inc == null) return;
            string key = Key(inc);
            DateTime through = Newest(inc);
            Entry old;
            // Acknowledging an older card of the same problem never takes back a later acknowledgement.
            if (acks.TryGetValue(key, out old))
            {
                var t = ParseTime(old.Through);
                if (t.HasValue && t.Value > through) through = t.Value;
            }
            acks[key] = new Entry { Key = key, Through = Format(through), At = Format(now ?? DateTime.Now) };
        }

        public void Unacknowledge(Incident inc)
        {
            if (inc != null) acks.Remove(Key(inc));
        }

        /// <summary>Missing or unreadable file: nothing acknowledged (an unreadable file is left as it is until the next save).</summary>
        public static EventAcks Load(string file = null)
        {
            var a = new EventAcks(file);
            try
            {
                string text = AtomicFile.ReadAllTextOrNull(a.file);
                if (text == null) return a;
                var data = Json.Deserialize<FileData>(text);
                if (data == null || data.Schema != 1 || data.Acks == null) return a;
                foreach (var e in data.Acks)
                    if (e != null && !string.IsNullOrEmpty(e.Key) && ParseTime(e.Through).HasValue) a.acks[e.Key] = e;
            }
            catch (Exception) { }
            return a;
        }

        public void Save(DateTime? now = null)
        {
            DateTime cutoff = (now ?? DateTime.Now) - KeepFor;
            var keep = acks.Values.Where(e => { var t = ParseTime(e.Through); return t.HasValue && t.Value >= cutoff; }).OrderBy(e => e.Key, StringComparer.Ordinal).ToList();
            acks.Clear();
            foreach (var e in keep) acks[e.Key] = e;
            AtomicFile.WriteAllText(file, Json.SerializeIndented(new FileData { Acks = keep }));
        }
    }
}
