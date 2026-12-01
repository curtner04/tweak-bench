using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.Eventing.Reader;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;
using System.Xml;

namespace TweakBench.Tools
{
    /// <summary>One Windows event log record, copied out of the log so no handles are kept.</summary>
    public sealed class LogEvent
    {
        /// <summary>Local time.</summary>
        public DateTime Time;
        /// <summary>"System" or "Application".</summary>
        public string Log = "";
        public string Provider = "";
        public int Id;
        /// <summary>1 critical, 2 error, 3 warning, 4 (or 0) information, 5 verbose.</summary>
        public int Level = 4;
        public string Message = "";
        public long RecordId;
        /// <summary>The event's data fields by name (or by position "0", "1"... when Windows gives them no names).</summary>
        public Dictionary<string, string> Data = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        public string Get(string name)
        {
            string v;
            return Data != null && Data.TryGetValue(name, out v) ? v : null;
        }

        public bool Is(string provider, params int[] ids)
        {
            return string.Equals(Provider, provider, StringComparison.OrdinalIgnoreCase) && (ids.Length == 0 || Array.IndexOf(ids, Id) >= 0);
        }

        public bool IsError { get { return Level == 1 || Level == 2; } }
        public bool IsWarning { get { return Level == 3; } }
        public bool IsInformation { get { return !IsError && !IsWarning; } }

        public string LevelName
        {
            get { return Level == 1 ? "Critical" : Level == 2 ? "Error" : Level == 3 ? "Warning" : Level == 5 ? "Verbose" : "Information"; }
        }

        /// <summary>Unique within the logs read: log name and record number.</summary>
        public string Key { get { return Log + "#" + RecordId.ToString(CultureInfo.InvariantCulture) + "#" + Provider + "#" + Id.ToString(CultureInfo.InvariantCulture); } }

        /// <summary>The first line of the message, at most <paramref name="max"/> characters.</summary>
        public string FirstLine(int max = 180)
        {
            string m = (Message ?? "").Trim();
            int nl = m.IndexOfAny(new[] { '\r', '\n' });
            if (nl >= 0) m = m.Substring(0, nl).Trim();
            if (m.Length > max) m = m.Substring(0, max - 1).TrimEnd() + "…";
            return m;
        }

        public override string ToString() { return Time.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + " " + Log + " " + Provider + " " + Id; }
    }

    public sealed class EventReadResult
    {
        public List<LogEvent> Events = new List<LogEvent>();
        /// <summary>Plain-English problems (a log could not be read, only the newest N were read).</summary>
        public List<string> Problems = new List<string>();
        public TimeSpan Took;
    }

    /// <summary>How many events are read at most from each log.</summary>
    public static class EventsLimits
    {
        /// <summary>Warnings, errors and the key information events (for "What matters").</summary>
        public const int AnalysisPerLog = 20000;
        /// <summary>Every event including information (for "All events" with Information ticked).</summary>
        public const int AllPerLog = 6000;
    }

    /// <summary>Reads the System and Application logs (read-only; neither needs administrator rights).</summary>
    public static class EventLogSource
    {
        public static readonly string[] Logs = { "System", "Application" };

        /// <summary>
        /// Information events the analysis needs even when only warnings and errors are read: Windows starting and stopping,
        /// who asked for a restart, and sleep and wake.
        /// </summary>
        public static readonly KeyValuePair<string, int[]>[] KeyInformation =
        {
            new KeyValuePair<string, int[]>(EventKnowledge.KernelGeneral, new[] { 1, 12, 13 }),
            new KeyValuePair<string, int[]>(EventKnowledge.KernelPower, new[] { 41, 42, 86, 107, 109, 187 }),
            new KeyValuePair<string, int[]>(EventKnowledge.KernelBoot, new[] { 20, 27, 30 }),
            new KeyValuePair<string, int[]>("EventLog", new[] { 6005, 6006, 6008 }),
            new KeyValuePair<string, int[]>("User32", new[] { 1074, 1076 }),
            new KeyValuePair<string, int[]>(EventKnowledge.PowerTroubleshooter, new[] { 1 }),
            new KeyValuePair<string, int[]>(EventKnowledge.WindowsUpdate, new[] { 19, 20, 21, 43 }),
            new KeyValuePair<string, int[]>(EventKnowledge.BugCheckProvider, new[] { 1001 }),
            new KeyValuePair<string, int[]>(EventKnowledge.Wer, new[] { 1001 }),
            new KeyValuePair<string, int[]>(EventKnowledge.MemoryDiagnostics, new[] { 1101, 1102, 1201, 1202 }),
            new KeyValuePair<string, int[]>("volmgr", new[] { 162 }),
        };

        /// <summary>
        /// The XPath query: everything after <paramref name="sinceUtc"/> (all levels), or only critical/error/warning events plus
        /// <paramref name="extra"/> information events.
        /// </summary>
        public static string XPath(DateTime sinceUtc, bool includeInformation, IEnumerable<KeyValuePair<string, int[]>> extra = null)
        {
            string time = "TimeCreated[@SystemTime>='" + sinceUtc.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture) + "']";
            if (includeInformation) return "*[System[" + time + "]]";
            var parts = new List<string> { "(Level=1 or Level=2 or Level=3)" };
            if (extra != null)
                foreach (var kv in extra)
                    parts.Add("(Provider[@Name='" + kv.Key + "'] and (" + string.Join(" or ", kv.Value.Select(i => "EventID=" + i.ToString(CultureInfo.InvariantCulture))) + "))");
            return "*[System[" + time + " and (" + string.Join(" or ", parts) + ")]]";
        }

        /// <summary>
        /// Reads events newer than <paramref name="sinceLocal"/> from both logs, newest first, at most <paramref name="maxPerLog"/> each.
        /// <paramref name="withData"/> also copies each event's data fields (slower; the analysis needs them).
        /// </summary>
        public static EventReadResult Read(DateTime sinceLocal, bool includeInformation, int maxPerLog, bool withData, CancellationToken ct)
        {
            var result = new EventReadResult();
            var watch = Stopwatch.StartNew();
            foreach (string log in Logs)
            {
                if (ct.IsCancellationRequested) break;
                string query = XPath(sinceLocal.ToUniversalTime(), includeInformation, includeInformation ? null : KeyInformation);
                int count = 0;
                DateTime? oldestRead = null;
                try
                {
                    var q = new EventLogQuery(log, PathType.LogName, query) { ReverseDirection = true };
                    using (var reader = new EventLogReader(q))
                    {
                        EventRecord record;
                        while ((record = reader.ReadEvent()) != null)
                        {
                            using (record)
                            {
                                if (count >= maxPerLog)
                                {
                                    result.Problems.Add("Only the newest " + maxPerLog.ToString("N0", CultureInfo.CurrentCulture) + " events from the " + log + " log were read (back to "
                                        + Short(oldestRead) + "), so the oldest part of this time range is missing and start-ups, shutdowns or crashes there are not analysed. Choose a shorter time range to see every event in it.");
                                    break;
                                }
                                var e = Copy(record, log, withData);
                                if (e != null) { result.Events.Add(e); count++; oldestRead = e.Time; }
                            }
                            if (ct.IsCancellationRequested) break;
                        }
                    }
                }
                catch (Exception ex)
                {
                    result.Problems.Add(count > 0
                        ? "The " + log + " log was only read partly (" + count.ToString("N0", CultureInfo.CurrentCulture) + " events, back to " + Short(oldestRead) + ") because Windows reported: " + ex.Message + " Results for the older part may be incomplete."
                        : "The " + log + " log could not be read: " + ex.Message);
                }
                // A log that wrapped no longer reaches back to the start of the range: say so, so a missing event is not read as "nothing happened".
                DateTime? oldest = OldestEvent(log);
                if (oldest.HasValue && oldest.Value > sinceLocal.AddMinutes(5))
                    result.Problems.Add("The " + log + " log only goes back to " + Short(oldest) + " (Windows overwrites its oldest events when the log is full), so nothing before that can be checked.");
            }
            result.Took = watch.Elapsed;
            return result;
        }

        static string Short(DateTime? t)
        {
            return t.HasValue ? t.Value.ToString("ddd d MMM", CultureInfo.CurrentCulture) + " " + t.Value.ToString("t", CultureInfo.CurrentCulture) : "the start";
        }

        /// <summary>The time of the oldest event still in a log, or null.</summary>
        public static DateTime? OldestEvent(string log)
        {
            try
            {
                using (var reader = new EventLogReader(new EventLogQuery(log, PathType.LogName) { ReverseDirection = false }))
                using (var record = reader.ReadEvent())
                {
                    if (record == null || !record.TimeCreated.HasValue) return null;
                    DateTime t = record.TimeCreated.Value;
                    return t.Kind == DateTimeKind.Utc ? t.ToLocalTime() : t;
                }
            }
            catch (Exception) { return null; }
        }

        internal static LogEvent Copy(EventRecord r, string log, bool withData)
        {
            DateTime? created = r.TimeCreated;
            if (!created.HasValue) return null;
            var e = new LogEvent
            {
                Time = created.Value.Kind == DateTimeKind.Utc ? created.Value.ToLocalTime() : created.Value,
                Log = log,
                Provider = r.ProviderName ?? "",
                Id = r.Id,
                Level = r.Level.HasValue ? r.Level.Value : 4,
                RecordId = r.RecordId ?? 0,
            };
            string message = null;
            try { message = r.FormatDescription(); } catch (Exception) { }
            if (withData || string.IsNullOrWhiteSpace(message))
            {
                try { ReadData(r.ToXml(), e.Data); } catch (Exception) { }
            }
            if (string.IsNullOrWhiteSpace(message))
            {
                var values = e.Data.Values.Where(v => !string.IsNullOrWhiteSpace(v)).ToList();
                if (values.Count == 0 && r.Properties != null)
                    try { values = r.Properties.Select(p => p.Value == null ? "" : Convert.ToString(p.Value, CultureInfo.InvariantCulture)).Where(v => v.Length > 0).ToList(); } catch (Exception) { }
                message = "Windows has no description for this event" + (values.Count > 0 ? ". Its data: " + string.Join("; ", values.Take(12)) : ".");
            }
            e.Message = Clean(message);
            return e;
        }

        /// <summary>Copies the EventData (or UserData) fields of an event's XML into <paramref name="into"/>.</summary>
        public static void ReadData(string xml, Dictionary<string, string> into)
        {
            if (string.IsNullOrEmpty(xml)) return;
            var doc = new XmlDocument();
            doc.LoadXml(xml);
            int index = 0;
            foreach (XmlNode node in doc.GetElementsByTagName("Data"))
            {
                var el = node as XmlElement;
                if (el == null) continue;
                string name = el.GetAttribute("Name");
                if (string.IsNullOrEmpty(name)) name = index.ToString(CultureInfo.InvariantCulture);
                into[name] = Clean(el.InnerText);
                index++;
            }
            // Some events (EventLog 6008) keep exact times only in their binary data.
            foreach (XmlNode node in doc.GetElementsByTagName("Binary"))
                if (!string.IsNullOrWhiteSpace(node.InnerText)) into["Binary"] = node.InnerText.Trim();
            if (index > 0) return;
            foreach (XmlNode node in doc.GetElementsByTagName("UserData"))
                foreach (XmlNode child in node.ChildNodes)
                    foreach (XmlNode field in child.ChildNodes)
                        if (field is XmlElement) into[field.LocalName] = Clean(field.InnerText);
        }

        /// <summary>Removes the invisible direction marks Windows puts around dates and trims every line's end.</summary>
        public static string Clean(string text)
        {
            if (string.IsNullOrEmpty(text)) return "";
            var sb = new StringBuilder(text.Length);
            foreach (char c in text) if (c != '‎' && c != '‏' && c != '‪' && c != '‬') sb.Append(c);
            string[] lines = sb.ToString().Replace("\r\n", "\n").Split('\n');
            return string.Join(Environment.NewLine, lines.Select(l => l.TrimEnd())).Trim();
        }

        /// <summary>Opens the classic Windows Event Viewer. Returns null, or a problem in plain words.</summary>
        public static string OpenWindowsEventViewer()
        {
            try
            {
                Process.Start(new ProcessStartInfo("eventvwr.msc") { UseShellExecute = true });
                return null;
            }
            catch (Exception ex) { return "Event Viewer could not be opened: " + ex.Message; }
        }
    }
}
