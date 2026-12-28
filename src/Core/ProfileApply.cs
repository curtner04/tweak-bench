using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace TweakBench.Core
{
    /// <summary>
    /// --apply-profile: makes this PC match a saved profile with no window, for setup scripts and unattended installs. One PC takes two
    /// passes: "machine" (administrator or SYSTEM) makes only the changes that need administrator rights, "user" only the ones in the
    /// signed-in person's own settings. Nothing here shows a message, restarts anything or makes a restore point; the JSON report says
    /// what happened and what still needs a restart. Everything Windows-specific comes in through <see cref="Host"/> so tests can run it.
    /// </summary>
    public static class ProfileApply
    {
        public const string Argument = "--apply-profile";

        /// <summary>Everything in scope matches the profile (tweaks this PC or this version does not have are listed, not counted).</summary>
        public const int Matches = 0;
        /// <summary>Bad arguments, not a profile, or the report cannot be written. Nothing changed.</summary>
        public const int BadInput = 1;
        /// <summary>At least one tweak failed; the others were applied.</summary>
        public const int SomeFailed = 2;
        /// <summary>"machine" without administrator rights, or "user" as an account that is not the signed-in person. Nothing changed.</summary>
        public const int WrongAccount = 3;
        /// <summary>Tweak Bench is open (or another apply is running) for this account. Nothing changed.</summary>
        public const int InUse = 4;

        public sealed class Options
        {
            public string ProfileFile, ReportFile;
            public ChangeScope Scope = ChangeScope.All;
            public bool DryRun;
        }

        /// <summary>What the command needs from the program around it.</summary>
        public sealed class Host
        {
            public string Version;
            public Func<ISystem> System;
            /// <summary>True for SYSTEM and the other service accounts, whose "current user" is nobody's.</summary>
            public Func<bool> IsServiceAccount;
            /// <summary>True when this runs elevated as someone else than the person signed in at the screen.</summary>
            public Func<bool> IsOtherAccount;
            /// <summary>Takes the locks the app window holds, until disposed. Null when they are taken.</summary>
            public Func<IDisposable> TakeLock;
            /// <summary>Loads this account's history; true = read-only (a dry run must not even set an unreadable file aside).</summary>
            public Func<bool, HistoryStore> History;
            /// <summary>Where the automatic profile is kept, or null.</summary>
            public ProfileStore Profiles;
            public Func<string, Tweak> Find = Catalog.Find;
            public Func<IEnumerable<Tweak>> All = () => Catalog.All;
            public Action<string> Output;
            public Action<string, Exception> Log;
        }

        sealed class Row
        {
            public string Id;
            public Tweak Tweak;
            public bool On;
            public string Result, Message = "";
            /// <summary>Something was (or, in a dry run, would be) changed, so its restart needs count.</summary>
            public bool Made;
        }

        sealed class Report
        {
            public Options Options = new Options();
            public string Message = "";
            public List<Row> Rows = new List<Row>();
            public bool Started;
        }

        /// <summary>Reads the arguments (args[0] is <see cref="Argument"/>). Returns what is wrong with them, or null.</summary>
        public static string Parse(string[] args, Options o)
        {
            string error = null;
            for (int i = 1; i < args.Length; i++)
            {
                string a = args[i];
                bool hasValue = i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal);
                if (a == "--dry-run") o.DryRun = true;
                else if (a == "--scope")
                {
                    string v = hasValue ? args[++i] : null;
                    if (v == "machine") o.Scope = ChangeScope.Machine;
                    else if (v == "user") o.Scope = ChangeScope.User;
                    else error = error ?? "--scope must be machine or user.";
                }
                else if (a == "--report")
                {
                    if (hasValue && !string.IsNullOrWhiteSpace(args[i + 1])) o.ReportFile = args[++i];
                    else error = error ?? "--report needs a file.";
                }
                else if (!a.StartsWith("--", StringComparison.Ordinal) && !string.IsNullOrWhiteSpace(a) && o.ProfileFile == null) o.ProfileFile = a;
                else error = error ?? "An argument was not recognized.";
            }
            if (o.ProfileFile == null) error = error ?? "No profile file was given.";
            if (o.Scope == ChangeScope.All) error = error ?? "--scope machine or --scope user is required.";
            return error;
        }

        /// <summary>Runs the command and returns the exit code. Never throws.</summary>
        public static int Run(string[] args, Host host)
        {
            var report = new Report();
            int code;
            try { code = RunCore(args, host, report); }
            catch (Exception ex)
            {
                Log(host, "Applying a profile stopped", ex);
                code = report.Started ? SomeFailed : BadInput;
                report.Message = "Something unexpected went wrong: " + ex.Message;
            }
            string text = Text(report, host.Version, code);
            if (report.Options.ReportFile != null)
            {
                try { WriteReport(report.Options.ReportFile, text); }
                catch (Exception ex) { Log(host, "The report could not be written", ex); }
            }
            try { if (host.Output != null) host.Output(text); } catch (Exception) { }
            return code;
        }

        static void Log(Host host, string message, Exception ex) { try { if (host.Log != null) host.Log(message, ex); } catch (Exception) { } }

        static int RunCore(string[] args, Host host, Report report)
        {
            Options o = report.Options;
            string wrong = Parse(args, o);
            // Find out now, not after the changes, that the report has nowhere to go.
            if (o.ReportFile != null)
            {
                string problem = null;
                try
                {
                    if (o.ProfileFile != null && string.Equals(Path.GetFullPath(o.ReportFile), Path.GetFullPath(o.ProfileFile), StringComparison.OrdinalIgnoreCase)) problem = "The report would replace the profile.";
                    else if (Directory.Exists(o.ReportFile)) problem = "The report must be a file, not a folder.";
                    else { WriteTemporary(o.ReportFile, ""); File.Delete(Temporary(o.ReportFile)); }
                }
                catch (Exception ex) { Log(host, "The report cannot be written", ex); problem = "The report cannot be written there."; }
                if (problem != null) { o.ReportFile = null; report.Message = wrong ?? problem; return BadInput; }
            }
            if (wrong != null) { report.Message = wrong; return BadInput; }

            Profile profile;
            try { profile = ProfileStore.Read(o.ProfileFile); }
            catch (Exception ex) { Log(host, "The profile could not be read", ex); report.Message = "The profile could not be read, or it is not a Tweak Bench profile."; return BadInput; }
            foreach (var same in profile.Tweaks.GroupBy(p => p.Id))
                if (same.Select(p => p.On).Distinct().Count() > 1) { report.Message = "The profile asks for " + same.Key + " both on and off."; return BadInput; }

            ISystem sys = host.System();
            if (o.Scope == ChangeScope.Machine && !sys.IsElevated) { report.Message = "--scope machine needs administrator rights."; return WrongAccount; }
            if (o.Scope == ChangeScope.User && host.IsServiceAccount()) { report.Message = "--scope user must run as the person whose settings change, not as a service account."; return WrongAccount; }
            if (o.Scope == ChangeScope.User && host.IsOtherAccount()) { report.Message = "The signed-in Windows account could not be verified. Run the user pass as that person with standard rights."; return WrongAccount; }
            if (o.Scope == ChangeScope.User && string.IsNullOrWhiteSpace(sys.UserSid)) { report.Message = Engine.AccountUnknown; return WrongAccount; }

            using (IDisposable held = host.TakeLock())
            {
                if (held == null) { report.Message = "Tweak Bench is open for this account. Close it and try again."; return InUse; }
                HistoryStore history = host.History(o.DryRun);
                if (history.LoadWarning != null) Log(host, history.LoadWarning, null);
                var engine = new Engine(sys, history, host.Find);
                List<Row> rows = BuildRows(profile, engine, host, o.Scope);
                report.Rows = rows;
                if (o.DryRun) Predict(rows, engine, o.Scope);
                else
                {
                    report.Started = true;
                    Apply(rows, engine, "Applied profile \"" + profile.Name + "\"" + (o.Scope == ChangeScope.Machine ? " (system-wide settings)" : " (this account's settings)"), o.Scope);
                    // The automatic profile describes a person's setup, so the system-wide pass leaves it alone.
                    if (o.Scope == ChangeScope.User && host.Profiles != null) AutoProfile.Update(engine, host.Profiles, host.Find);
                }
                return rows.Any(r => r.Result == "failed") ? SomeFailed : Matches;
            }
        }

        // ------------------------------------------------------------------------------------------------ what to do

        /// <summary>One row per tweak of the profile, plus the alternatives that must go off. Rows still to be applied have no result yet.</summary>
        static List<Row> BuildRows(Profile profile, Engine engine, Host host, ChangeScope scope)
        {
            var rows = profile.Tweaks.GroupBy(p => p.Id).Select(g => new Row { Id = g.Key, On = g.First().On, Tweak = host.Find(g.Key) }).ToList();
            foreach (Row r in rows)
            {
                if (r.Tweak == null) { r.Result = "unknown"; r.Message = "This version of Tweak Bench does not have this tweak."; continue; }
                if (!Engine.HasScope(r.Tweak, scope)) { r.Result = "other_scope"; continue; }
                TweakStatus st = engine.Status(r.Tweak, scope);
                if (st.State == TweakState.Unavailable) { r.Result = "unavailable"; r.Message = st.Reason ?? "Not available on this PC."; }
                // Changing what cannot be read would be repeated on every run, with no way back.
                else if (st.State == TweakState.Unknown) { r.Result = "failed"; r.Message = "Its current state could not be read, so nothing was changed."; }
            }

            // Alternatives (such as two power plans) cannot be on together: the last one listed wins, as when they are chosen in the app.
            foreach (var group in rows.Where(r => r.Result == null && r.On && r.Tweak.ExclusiveGroup != null).GroupBy(r => r.Tweak.ExclusiveGroup).ToList())
            {
                Row winner = group.Last();
                foreach (Row r in group)
                    if (r != winner) { r.Result = "failed"; r.Message = "Only one of these can be on, and the profile also asks for \"" + winner.Tweak.Title + "\"."; }
                if (engine.Status(winner.Tweak, scope).State == TweakState.On) continue;
                foreach (Tweak other in host.All().Where(t => t.ExclusiveGroup == group.Key && t.Id != winner.Id && Engine.HasScope(t, scope)).ToList())
                    if (rows.All(r => r.Id != other.Id) && engine.Status(other, scope).State == TweakState.On)
                        rows.Add(new Row { Id = other.Id, Tweak = other, On = false, Message = "Not in the profile: it cannot be on together with \"" + winner.Tweak.Title + "\"." });
            }
            foreach (Row r in rows)
                if (r.Result == null && !r.On && Satisfied(r, rows, engine, scope)) r.Result = "already";
            return rows;
        }

        /// <summary>
        /// True when the tweak is as the profile wants it. An "off" tweak may look partly on because it shares a value with the alternative
        /// that is meant to be on; that value belongs to the alternative.
        /// </summary>
        static bool Satisfied(Row row, List<Row> rows, Engine engine, ChangeScope scope)
        {
            TweakStatus st = engine.Status(row.Tweak, scope);
            if (row.On) return st.State == TweakState.On;
            if (st.State == TweakState.Off) return true;
            if (st.State != TweakState.Partial || row.Tweak.ExclusiveGroup == null) return false;
            Row winner = rows.FirstOrDefault(r => r.On && r.Tweak != null && r.Tweak.ExclusiveGroup == row.Tweak.ExclusiveGroup && (r.Result == null || r.Result == "already" || r.Result == "changed"));
            return winner != null && st.Changes.Where(c => c.On == true).All(c => winner.Tweak.Changes.Any(w => SameTarget(c.Change, w)));
        }

        static bool SameTarget(Change a, Change b)
        {
            var x = a as RegValue; var y = b as RegValue;
            return x != null && y != null && x.Hive == y.Hive && string.Equals(x.Path, y.Path, StringComparison.OrdinalIgnoreCase)
                && string.Equals(x.Name, y.Name, StringComparison.OrdinalIgnoreCase) && Reg.Same(x.ValueKind, x.On, y.ValueKind, y.On);
        }

        // ------------------------------------------------------------------------------------------------ dry run and apply

        static void Predict(List<Row> rows, Engine engine, ChangeScope scope)
        {
            foreach (Row r in rows.Where(x => x.Result == null).ToList())
            {
                if (Satisfied(r, rows, engine, scope)) { r.Result = "already"; continue; }
                TweakStatus status = engine.Status(r.Tweak, scope);
                if (!r.On && status.TurnOffBlocked != null) { r.Result = "failed"; r.Message = status.TurnOffBlocked; continue; }
                bool refused = !engine.System.IsElevated && status.Changes.Any(c => c.On != r.On && c.Change is RegValue && ((RegValue)c.Change).IsUserPolicy);
                if (refused) { r.Result = "failed"; r.Message = Reg.UserPolicyReason; continue; }
                r.Result = "changed";
                r.Made = true;
            }
        }

        static void Apply(List<Row> rows, Engine engine, string label, ChangeScope scope)
        {
            // "Off" first, so taking an alternative back cannot undo the one that is meant to be on. A power plan is an alternative too, and
            // other tweaks set values inside the active plan: those are taken back before the plan changes back, and set after it changes.
            List<Row> todo = rows.Where(r => r.Result == null).OrderBy(r => !r.On ? (r.Tweak.ExclusiveGroup == null ? 0 : 1) : r.Tweak.ExclusiveGroup != null ? 2 : 3).ToList();
            BatchResult batch = engine.Apply(todo.Select(r => new PlanItem(r.Tweak, r.On)).ToList(), label, null, scope);
            for (int i = 0; i < todo.Count; i++)
            {
                Row r = todo[i];
                ItemResult item = batch.Items[i];
                r.Made = item.Ok && !item.Skipped;
                r.Result = !item.Ok ? "failed" : item.Skipped ? "already" : "changed";
                if (!item.Ok) r.Message = item.Message;
                else if (r.Made && batch.HistoryError != null) r.Message = (r.Message + " Changed, but it could not be saved to History, so it cannot be undone from there.").Trim();
            }
            // Exit code 0 promises a match, so look again: another program, or a later tweak, may have changed something back.
            foreach (Row r in rows)
                if ((r.Result == "changed" || r.Result == "already") && !Satisfied(r, rows, engine, scope))
                {
                    r.Result = "failed";
                    r.Message = r.Made ? "The change was made, but Windows does not report it as " + (r.On ? "on" : "off") + "." : "It no longer matches the profile after the other changes.";
                }
        }

        // ------------------------------------------------------------------------------------------------ the report

        static string Text(Report report, string version, int code)
        {
            Options o = report.Options;
            Func<Takes, bool> needs = e => report.Rows.Any(r => r.Made && r.Tweak.TakesEffect == e);
            var data = new Dictionary<string, object>
            {
                { "schema", 1 },
                { "version", version },
                { "scope", o.Scope == ChangeScope.Machine ? "machine" : o.Scope == ChangeScope.User ? "user" : null },
                { "dry_run", o.DryRun },
                { "exit_code", code },
                { "message", Clean(report.Message) },
                { "needs_explorer_restart", needs(Takes.ExplorerRestart) },
                { "needs_sign_out", needs(Takes.SignOut) },
                { "needs_pc_restart", needs(Takes.PcRestart) },
                { "tweaks", report.Rows.Select(r => new Dictionary<string, object>
                    {
                        { "id", r.Id },
                        { "title", r.Tweak == null ? "" : r.Tweak.Title },
                        { "want", r.On ? "on" : "off" },
                        { "result", r.Result ?? "failed" },
                        { "message", Clean(r.Message) },
                    }).ToList() },
            };
            // Plain ASCII, so the text on standard output is the same whatever the console's code page is.
            var sb = new StringBuilder();
            foreach (char c in Json.SerializeIndented(data)) { if (c < 128) sb.Append(c); else sb.Append("\\u").Append(((int)c).ToString("x4")); }
            return sb.ToString();
        }

        static readonly Regex FilePath = new Regex(@"(?:\b[A-Za-z]:\\|(?<![\w\\])\\\\)(?:[^\\/:*?""<>|\r\n]+\\)*([^\\/:*?""<>|\r\n\s]*)", RegexOptions.Compiled);

        /// <summary>Leaves out what identifies the PC or the person: folders of file paths, the computer name and the user name.</summary>
        public static string Clean(string message)
        {
            string text = FilePath.Replace(message ?? "", "$1");
            foreach (string name in new[] { Environment.UserName, Environment.MachineName })
                if (!string.IsNullOrEmpty(name) && !string.Equals(name, "SYSTEM", StringComparison.OrdinalIgnoreCase))
                    text = Regex.Replace(text, @"(?<!\w)" + Regex.Escape(name) + @"(?!\w)", "(name)");
            return text.Trim();
        }

        static string Temporary(string file) { return Path.GetFullPath(file) + ".tmp"; }

        static void WriteTemporary(string file, string text)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(file)));
            File.WriteAllText(Temporary(file), text, new UTF8Encoding(false));
        }

        static void WriteReport(string file, string text)
        {
            WriteTemporary(file, text);
            if (File.Exists(file)) File.Replace(Temporary(file), Path.GetFullPath(file), null);
            else File.Move(Temporary(file), Path.GetFullPath(file));
        }
    }
}
