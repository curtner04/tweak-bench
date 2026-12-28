using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using TweakBench.Core;

namespace TweakBench.Tests
{
    /// <summary>--apply-profile: the two passes, exit codes, report, dry run, and undoing one half of a mixed tweak.</summary>
    public static class ProfileApplyTests
    {
        const string MachineKey = @"SOFTWARE\TweakBenchTest";

        /// <summary>One run of the command against an in-memory PC. The history file is the account's.</summary>
        sealed class Rig
        {
            public MemorySystem Sys;
            public string Folder, HistoryFile, Output;
            public bool Service, Other, Open;
            public int LocksTaken, LocksHeld;
            public Tweak[] Tweaks;
            public List<string> Writes = new List<string>();
            public Func<string, bool> Refuse;

            public Rig(T t, MemorySystem sys, params Tweak[] tweaks)
            {
                Sys = sys; Tweaks = tweaks; Folder = t.TempFolder(); HistoryFile = Path.Combine(Folder, "history.json");
                Watch();
            }

            public void Watch() { Sys.FailWhen = what => { Writes.Add(what); return Refuse != null && Refuse(what); }; }

            sealed class Held : IDisposable { public Rig Rig; public void Dispose() { Rig.LocksHeld--; } }

            public int Run(params string[] args)
            {
                Writes.Clear();
                Output = null;
                return ProfileApply.Run(new[] { ProfileApply.Argument }.Concat(args).ToArray(), new ProfileApply.Host
                {
                    Version = "9.9.9",
                    System = () => Sys,
                    IsServiceAccount = () => Service,
                    IsOtherAccount = () => Other,
                    TakeLock = () => { if (Open) return null; LocksTaken++; LocksHeld++; return new Held { Rig = this }; },
                    History = readOnly => readOnly ? HistoryStore.ReadOnly(HistoryFile) : HistoryStore.Load(HistoryFile),
                    Find = id => Tweaks.FirstOrDefault(x => x.Id == id),
                    All = () => Tweaks,
                    Output = text => Output = text,
                });
            }

            public string Profile(params string[] items)
            {
                string file = Path.Combine(Folder, "profile.json");
                ProfileStore.SaveTo(new Profile { Name = "Test", Tweaks = items.Select(i => new ProfileItem { Id = i.TrimStart('-'), On = !i.StartsWith("-", StringComparison.Ordinal) }).ToList() }, file);
                return file;
            }

            public int Pass(string scope, string profile, params string[] more) { return Run(new[] { profile, "--scope", scope }.Concat(more).ToArray()); }

            public Dictionary<string, object> Json { get { return TweakBench.Core.Json.Deserialize<Dictionary<string, object>>(Output); } }
            public Dictionary<string, object> Row(string id)
            {
                return ((System.Collections.ArrayList)Json["tweaks"]).Cast<Dictionary<string, object>>().Single(r => (string)r["id"] == id);
            }
            public string Result(string id) { return (string)Row(id)["result"]; }
            public Engine Engine() { return new Engine(Sys, HistoryStore.Load(HistoryFile), id => Tweaks.FirstOrDefault(x => x.Id == id)); }
        }

        static Tweak Mixed(string id = "test.mixed")
        {
            return TestKit.Make(id, Reg.Dword(Hive.Machine, MachineKey, "M", 1), Reg.Dword(Hive.User, TestKit.Key, "U", 1, 0));
        }

        public static void Run(T t)
        {
            Halves(t);
            OneFailure(t);
            Skipped(t);
            ExitCodes(t);
            DryRun(t);
            ReportFile(t);
            Alternatives(t);
            ScopedOff(t);
            ScopedAccountHistory(t);
            HalfUndo(t);
            UserPolicy(t);
            Cleaning(t);
            WholeCatalog(t);
        }

        static void Halves(T t)
        {
            Tweak mixed = Mixed();
            mixed.TakesEffect = Takes.ExplorerRestart;
            var rig = new Rig(t, new MemorySystem(), mixed);
            string p = rig.Profile("test.mixed");

            t.Equal(0, rig.Pass("machine", p), "machine pass succeeds");
            t.Equal("changed", rig.Result("test.mixed"), "machine half changed");
            t.Equal(1u, TestKit.Dword(rig.Sys, "M", Hive.Machine, MachineKey).Value, "machine value written");
            t.Check(!rig.Writes.Any(w => w.Contains("HKCU")), "the machine pass never writes the user's hive");
            t.Check((bool)rig.Json["needs_explorer_restart"], "the report asks for an Explorer restart");
            t.Equal(0, rig.Pass("machine", p), "second machine pass succeeds although the user half is still off");
            t.Equal("already", rig.Result("test.mixed"), "second machine pass has nothing to do");
            t.Equal(0, rig.Writes.Count, "second machine pass writes nothing");
            t.Check(!(bool)rig.Json["needs_explorer_restart"], "nothing changed: no restart needed");

            rig.Sys.IsElevated = false;
            t.Equal(0, rig.Pass("user", p), "user pass works without administrator rights");
            t.Equal("changed", rig.Result("test.mixed"), "user half changed");
            t.Check(rig.Writes.Count > 0 && rig.Writes.All(w => w.Contains("HKCU")), "the user pass writes only the user's hive");
            t.Equal(TweakState.On, rig.Engine().Status(mixed).State, "both passes together turn the whole tweak on");
            int batches = rig.Engine().History.Batches.Count;
            t.Equal(0, rig.Pass("user", p), "second user pass succeeds");
            t.Equal(0, rig.Writes.Count, "second user pass writes nothing");
            t.Equal(batches, rig.Engine().History.Batches.Count, "a pass without changes adds no history");
            t.Equal(0, rig.LocksHeld, "the locks are released");

            // A half that is missing on this PC does not get in the way of the other one.
            Tweak half = TestKit.Make("test.half", Reg.Dword(Hive.User, TestKit.Key, "H", 1), Custom.Make("Needs a thing", s => false, s => { }, s => { }, true, null, s => "The thing is missing."));
            var rig2 = new Rig(t, new MemorySystem(), half);
            string p2 = rig2.Profile("test.half");
            t.Equal(0, rig2.Pass("user", p2), "user half applies when the machine half is unavailable");
            t.Equal("changed", rig2.Result("test.half"), "user half changed");
            rig2.Pass("machine", p2);
            t.Equal("unavailable", rig2.Result("test.half"), "machine half is unavailable");
        }

        static void OneFailure(T t)
        {
            Tweak a = TestKit.Make("test.a", Reg.Dword(Hive.User, TestKit.Key, "A", 1));
            Tweak b = TestKit.Make("test.b", Reg.Dword(Hive.User, TestKit.Key, "B1", 1), Reg.Dword(Hive.User, TestKit.Key, "B2", 1));
            Tweak c = TestKit.Make("test.c", Reg.Dword(Hive.User, TestKit.Key, "C", 1));
            var rig = new Rig(t, new MemorySystem(), a, b, c);
            rig.Refuse = w => w.EndsWith("\\B2", StringComparison.Ordinal);
            string p = rig.Profile("test.a", "test.b", "test.c");
            t.Equal(2, rig.Pass("user", p), "a failed tweak gives exit code 2");
            t.Equal("changed", rig.Result("test.a"), "the one before is applied");
            t.Equal("failed", rig.Result("test.b"), "the failed one is listed");
            t.Check(((string)rig.Row("test.b")["message"]).Contains("Nothing was left changed"), "the message says it was rolled back");
            t.Equal("changed", rig.Result("test.c"), "the one after is applied");
            t.Equal(null, TestKit.Dword(rig.Sys, "B1"), "the failed tweak is rolled back");
            rig.Refuse = null;
            t.Equal(0, rig.Pass("user", p), "running again finishes the rest");

            Tweak blind = TestKit.Make("test.blind", Custom.Make("Cannot tell", s => null, s => { throw new InvalidOperationException("must not run"); }, s => { }, false));
            var rig2 = new Rig(t, new MemorySystem(), blind);
            t.Equal(2, rig2.Pass("user", rig2.Profile("test.blind")), "a state that cannot be read is a failure");
            t.Check(((string)rig2.Row("test.blind")["message"]).Contains("could not be read"), "with its reason");

            // Applying "works", but nothing changed: exit code 0 would be a false promise.
            Tweak hollow = TestKit.Make("test.hollow", Custom.Make("Does nothing", s => false, s => { }, s => { }, false));
            var rig3 = new Rig(t, new MemorySystem(), hollow);
            t.Equal(2, rig3.Pass("user", rig3.Profile("test.hollow")), "a change Windows does not report is a failure");
        }

        static void Skipped(T t)
        {
            Tweak machine = TestKit.Make("test.machine", Reg.Dword(Hive.Machine, MachineKey, "M", 1));
            Tweak win10 = TestKit.Make("test.win10", Reg.Dword(Hive.User, TestKit.Key, "W", 1)); win10.MaxBuild = 19045;
            var rig = new Rig(t, new MemorySystem(), machine, win10);
            t.Equal(0, rig.Pass("user", rig.Profile("test.machine", "test.win10", "test.nobody")), "skipped tweaks are not failures");
            t.Equal("other_scope", rig.Result("test.machine"), "a system-wide tweak is for the other pass");
            t.Equal("unavailable", rig.Result("test.win10"), "a tweak for another Windows is unavailable");
            t.Equal("unknown", rig.Result("test.nobody"), "a tweak this version does not have is unknown");
            t.Equal(0, rig.Writes.Count, "nothing is written for them");
        }

        static void ExitCodes(T t)
        {
            var rig = new Rig(t, new MemorySystem(), Mixed());
            string p = rig.Profile("test.mixed");
            t.Equal(1, rig.Run(), "no arguments: 1");
            t.Equal(1, rig.Run(p), "no scope: 1");
            t.Equal(1, rig.Run(p, "--scope", "all"), "unknown scope: 1");
            t.Equal(1, rig.Run(p, "--scope"), "scope without a value: 1");
            t.Equal(1, rig.Pass("user", p, "--force"), "unknown argument: 1");
            t.Equal(1, rig.Pass("user", p, "--report"), "report without a file: 1");
            t.Equal(1, rig.Pass("user", p, "--report", p), "the report must not replace the profile");
            t.Equal(1, rig.Run(p, "--report", p), "not even when another argument is wrong");
            t.Equal(1, ProfileStore.Read(p).Tweaks.Count, "the profile is still there");
            t.Equal(1, rig.Pass("user", Path.Combine(rig.Folder, "none.json")), "missing profile: 1");
            string bad = Path.Combine(rig.Folder, "bad.json");
            File.WriteAllText(bad, "{ \"Schema\": 7 }");
            t.Equal(1, rig.Pass("user", bad), "not a profile: 1");
            File.WriteAllText(bad, "not json");
            t.Equal(1, rig.Pass("user", bad), "not JSON: 1");
            t.Equal(1, rig.Pass("user", rig.Profile("test.mixed", "-test.mixed")), "both on and off: 1");
            t.Equal(1, Convert.ToInt32(rig.Json["exit_code"]), "the report repeats the exit code");
            t.Check(!string.IsNullOrEmpty((string)rig.Json["message"]), "and says why");

            p = rig.Profile("test.mixed");
            rig.Sys.IsElevated = false;
            t.Equal(3, rig.Pass("machine", p), "machine without administrator rights: 3");
            rig.Sys.IsElevated = true;
            rig.Service = true;
            t.Equal(3, rig.Pass("user", p), "user as SYSTEM: 3");
            rig.Service = false; rig.Other = true;
            t.Equal(3, rig.Pass("user", p), "user elevated as someone else: 3");
            rig.Other = false; rig.Open = true;
            t.Equal(4, rig.Pass("user", p), "window open: 4");
            t.Equal(0, rig.LocksTaken, "none of these got as far as the locks");
            t.Check(!rig.Sys.KeyExists(Hive.User, TestKit.Key) && !rig.Sys.KeyExists(Hive.Machine, MachineKey), "none of these changed anything");
            t.Check(!File.Exists(rig.HistoryFile), "none of these wrote history");
            rig.Open = false;
            rig.Service = true;
            t.Equal(0, rig.Pass("machine", p), "machine as SYSTEM works");
        }

        static void DryRun(T t)
        {
            var rig = new Rig(t, new MemorySystem(), Mixed());
            string p = rig.Profile("test.mixed");
            File.WriteAllText(rig.HistoryFile, "broken");
            t.Equal(0, rig.Pass("user", p, "--dry-run"), "dry run succeeds");
            t.Check((bool)rig.Json["dry_run"], "the report says it was a dry run");
            t.Equal("changed", rig.Result("test.mixed"), "it lists what would change");
            t.Equal(0, rig.Writes.Count, "a dry run writes nothing to Windows");
            t.Equal("broken", File.ReadAllText(rig.HistoryFile), "a dry run leaves even an unreadable history alone");
            t.Equal(2, Directory.GetFiles(rig.Folder).Length, "a dry run leaves no files behind");
        }

        static void ReportFile(T t)
        {
            Tweak fancy = Mixed();
            fancy.Title = "Caf\u00e9 \u201cmode\u201d";
            var rig = new Rig(t, new MemorySystem(), fancy);
            string file = Path.Combine(rig.Folder, "out", "report.json");
            string p = rig.Profile("test.mixed");
            rig.Pass("user", p, "--report", file);
            byte[] bytes = File.ReadAllBytes(file);
            t.Equal((byte)'{', bytes[0], "no byte order mark");
            t.Equal(rig.Output, File.ReadAllText(file), "the same text goes to standard output");
            t.Check(bytes.All(b => b < 128), "the report is plain ASCII");
            t.Equal(fancy.Title, (string)rig.Row("test.mixed")["title"], "titles survive the escaping");
            t.Equal("9.9.9", (string)rig.Json["version"], "version");
            t.Equal("user", (string)rig.Json["scope"], "scope");
            t.Equal("on", (string)rig.Row("test.mixed")["want"], "want");
            rig.Pass("user", p, "--report", file);
            t.Equal("already", rig.Result("test.mixed"), "a second report replaces the first");
            t.Equal(1, Directory.GetFiles(Path.GetDirectoryName(file)).Length, "no temporary or previous file stays behind");
            t.Equal(1, rig.Pass("machine", p, "--report", rig.Folder), "a report that cannot be written stops the run");
            t.Equal(0, rig.Writes.Count, "before anything changes");
        }

        static void Alternatives(T t)
        {
            // Two alternatives that share a value, like the Windows Update install modes.
            Tweak night = TestKit.Make("test.night", Reg.Dword(Hive.User, TestKit.Key, "Auto", 0), Reg.Dword(Hive.User, TestKit.Key, "Mode", 4), Reg.Dword(Hive.User, TestKit.Key, "Hour", 3));
            Tweak ask = TestKit.Make("test.ask", Reg.Dword(Hive.User, TestKit.Key, "Auto", 0), Reg.Dword(Hive.User, TestKit.Key, "Mode", 3));
            night.ExclusiveGroup = ask.ExclusiveGroup = "modes";
            foreach (string[] profile in new[] { new[] { "test.ask", "-test.night" }, new[] { "-test.night", "test.ask" }, new[] { "test.ask" } })
            {
                var rig = new Rig(t, new MemorySystem(), night, ask);
                foreach (Change c in night.Changes) c.Apply(rig.Sys);
                string p = rig.Profile(profile), what = string.Join(" ", profile);
                t.Equal(0, rig.Pass("user", p), what + ": switches over");
                t.Equal(TweakState.On, rig.Engine().Status(ask).State, what + ": the wanted one is on");
                t.Equal(null, TestKit.Dword(rig.Sys, "Hour"), what + ": the other one's own value is gone");
                t.Equal("changed", rig.Result("test.night"), what + ": the other one is listed");
                t.Equal(0, rig.Pass("user", p), what + ": second run");
                t.Equal(0, rig.Writes.Count, what + ": second run writes nothing");
            }
            var both = new Rig(t, new MemorySystem(), night, ask);
            string two = both.Profile("test.night", "test.ask");
            t.Equal(2, both.Pass("user", two), "two alternatives both on is a failure");
            t.Equal("failed", both.Result("test.night"), "the first one loses");
            t.Equal("changed", both.Result("test.ask"), "the last one wins");
            both.Pass("user", two);
            t.Equal(0, both.Writes.Count, "and they do not take turns");
        }

        static void ScopedOff(T t)
        {
            Tweak mixed = Mixed();
            var rig = new Rig(t, new MemorySystem(), mixed);
            rig.Sys.Seed(Hive.User, TestKit.Key, "U", RegKind.Dword, 7u);
            rig.Sys.Seed(Hive.Machine, MachineKey, "M", RegKind.Dword, 8u);
            TestKit.On(rig.Engine(), mixed);     // the app turns on both halves in one entry
            string off = rig.Profile("-test.mixed");
            t.Equal(0, rig.Pass("user", off), "user half off");
            t.Equal(7u, TestKit.Dword(rig.Sys, "U").Value, "its earlier value is back");
            t.Equal(1u, TestKit.Dword(rig.Sys, "M", Hive.Machine, MachineKey).Value, "the machine half is still on");
            t.Check(rig.Engine().Status(mixed).HasUndo, "the entry stays open for the machine half");
            t.Equal(0, rig.Pass("machine", off), "machine half off");
            t.Equal(8u, TestKit.Dword(rig.Sys, "M", Hive.Machine, MachineKey).Value, "its earlier value is back too");
            t.Check(!rig.Engine().Status(mixed).HasUndo, "now the entry is used up");

            // Two half entries in one history: turning the tweak off in the app uses both.
            string on = rig.Profile("test.mixed");
            rig.Pass("machine", on);
            rig.Pass("user", on);
            t.Check(TestKit.Off(rig.Engine(), mixed).Items[0].Ok, "the app turns the whole tweak off");
            t.Equal(7u, TestKit.Dword(rig.Sys, "U").Value, "user value restored from its entry");
            t.Equal(8u, TestKit.Dword(rig.Sys, "M", Hive.Machine, MachineKey).Value, "machine value restored from the other entry");

            // Partly on before Tweak Bench: "off" still means off.
            Tweak pair = TestKit.Make("test.pair", Reg.Dword(Hive.User, TestKit.Key, "P1", 1), Reg.Dword(Hive.User, TestKit.Key, "P2", 1));
            var rig2 = new Rig(t, new MemorySystem(), pair);
            rig2.Sys.Seed(Hive.User, TestKit.Key, "P1", RegKind.Dword, 1u);
            t.Equal(0, rig2.Pass("user", rig2.Profile("test.pair")), "partly on becomes on");
            t.Equal(0, rig2.Pass("user", rig2.Profile("-test.pair")), "and off");
            t.Equal(TweakState.Off, rig2.Engine().Status(pair).State, "completely");
        }

        static void ScopedAccountHistory(T t)
        {
            var mixed = Mixed();
            foreach (bool legacy in new[] { false, true })
            {
                var rig = new Rig(t, new MemorySystem(), mixed);
                rig.Sys.Seed(Hive.User, TestKit.Key, "U", RegKind.Dword, 7u);
                rig.Sys.Seed(Hive.Machine, MachineKey, "M", RegKind.Dword, 8u);
                var first = rig.Engine();
                string sid = rig.Sys.UserSid;
                var source = TestKit.On(first, mixed).Batch;
                if (legacy) { source.UserSid = null; first.History.Save(); }
                else rig.Sys.UserSid = "S-1-5-21-101-202-303-1002";
                string off = rig.Profile("-test.mixed");
                string before = File.ReadAllText(rig.HistoryFile);
                t.Equal(ProfileApply.SomeFailed, rig.Pass("user", off, "--dry-run"), "dry run predicts an unverified personal restore");
                t.Equal("failed", rig.Result(mixed.Id), "dry run explains the blocked row");
                t.Equal(ProfileApply.SomeFailed, rig.Pass("user", off), "no unattended override for unverified history");
                t.Check(!rig.Output.Contains(sid) && !rig.Output.Contains(rig.Sys.UserSid), "profile reports omit both account IDs");
                t.Equal(0, rig.Writes.Count, "refused user pass makes no writes");
                t.Check(!TestKit.Off(rig.Engine(), mixed).Items.Single().Ok, "full Off refuses a mixed restore before touching either half");
                t.Equal(0, rig.Writes.Count, "blocked mixed restore avoids partial changes");
                t.Equal(before, File.ReadAllText(rig.HistoryFile), "blocked restores keep original history");
                t.Equal(0, rig.Pass("machine", off), "same-PC machine pass can use the machine half");
                t.Equal(8u, TestKit.Dword(rig.Sys, "M", Hive.Machine, MachineKey).Value, "machine-only restore keeps the saved machine value");
                t.Equal(1u, TestKit.Dword(rig.Sys, "U").Value, "machine pass never restores the personal value");
                t.Check(rig.Engine().History.Batches.First().Entries.Single().CanUndo, "machine pass preserves unverified account history");
                rig.Sys.UserSid = null;
                t.Equal(ProfileApply.WrongAccount, rig.Pass("user", off), "user pass stops if Windows account ID is unavailable");
                t.Equal(ProfileApply.WrongAccount, rig.Pass("user", off, "--dry-run"), "dry run checks the account too");
                if (!legacy)
                {
                    rig.Sys.UserSid = sid;
                    t.Equal(0, rig.Pass("user", off), "original account restores its own scoped values");
                    t.Equal(7u, TestKit.Dword(rig.Sys, "U").Value, "the personal half survived the machine pass");
                }
            }

            // With histories from two accounts, only the right account can consume each set of saved values.
            var both = new Rig(t, new MemorySystem(), mixed);
            var on = both.Profile(mixed.Id);
            string accountA = both.Sys.UserSid;
            both.Sys.Seed(Hive.User, TestKit.Key, "U", RegKind.Dword, 4u);
            both.Pass("user", on);
            both.Sys.UserSid = "S-1-5-21-101-202-303-1002";
            both.Sys.Seed(Hive.User, TestKit.Key, "U", RegKind.Dword, 6u);
            both.Pass("user", on);
            both.Sys.UserSid = accountA;
            t.Equal(0, both.Pass("user", both.Profile("-test.mixed")), "earlier matching account wins over a newer foreign entry");
            t.Equal(4u, TestKit.Dword(both.Sys, "U").Value, "original account gets its own prior value");
            var entries = both.Engine().History.Batches;
            t.Check(!entries[0].Entries[0].CanUndo && entries[1].Entries[0].CanUndo, "other account's entry remains open");
        }

        static void HalfUndo(T t)
        {
            Tweak mixed = Mixed();
            var rig = new Rig(t, new MemorySystem(), mixed);
            rig.Pass("machine", rig.Profile("test.mixed"));
            File.Move(rig.HistoryFile, rig.HistoryFile + ".system");    // SYSTEM keeps its own history
            rig.Sys.IsElevated = false;
            rig.Pass("user", rig.Profile("test.mixed"));
            Engine app = rig.Engine();
            HistoryBatch batch = app.History.Batches.Single();
            t.Equal(1, batch.Entries[0].Before.Count, "the entry holds only the user half");
            t.Equal(null, app.CannotUndo(batch, batch.Entries[0]), "the user half can be undone without administrator rights");
            t.Check(app.Undo(batch, batch.Entries[0]).Ok, "undo works");
            t.Equal(null, TestKit.Dword(rig.Sys, "U"), "the user value is gone");
            t.Equal(1u, TestKit.Dword(rig.Sys, "M", Hive.Machine, MachineKey).Value, "the machine half stays");

            // An entry with both halves still needs administrator rights.
            var whole = new Rig(t, new MemorySystem(), mixed);
            TestKit.On(whole.Engine(), mixed);
            whole.Sys.IsElevated = false;
            Engine e = whole.Engine();
            t.Check(e.CannotUndo(e.History.Batches[0], e.History.Batches[0].Entries[0]) != null, "a whole entry still needs administrator rights");
        }

        static void UserPolicy(T t)
        {
            Tweak policy = TestKit.Make("test.policy", Reg.Dword(Hive.User, @"Software\Policies\TweakBenchTest", "P", 1), Reg.Dword(Hive.User, TestKit.Key, "Q", 1));
            var rig = new Rig(t, new MemorySystem(elevated: false), policy);
            rig.Refuse = w => w.IndexOf(@"HKCU\Software\Policies", StringComparison.OrdinalIgnoreCase) >= 0;
            string p = rig.Profile("test.policy");
            t.Equal(2, rig.Pass("user", p, "--dry-run"), "a dry run already knows that a policy value needs administrator rights");
            t.Check(((string)rig.Row("test.policy")["message"]).Contains("administrators"), "and says so");
            t.Equal(2, rig.Pass("user", p), "the refused write is a failure");
            t.Check(((string)rig.Row("test.policy")["message"]).Contains("Nothing was left changed"), "a refused write is not reported as a failed rollback");
            t.Equal(null, TestKit.Dword(rig.Sys, "Q"), "the rest of the tweak is not changed either");
            rig.Refuse = null; rig.Sys.IsElevated = true;
            t.Equal(0, rig.Pass("user", p), "with administrator rights the same pass works");

            // The catalog's own ones, so the documentation stays right.
            t.Equal("privacy.turn-off-copilot-policy, start.no-web-search",
                string.Join(", ", Catalog.All.Where(x => x.Changes.OfType<RegValue>().Any(c => c.IsUserPolicy)).Select(x => x.Id).OrderBy(x => x, StringComparer.Ordinal)), "tweaks with a per-user policy value");
        }

        static void Cleaning(T t)
        {
            t.Equal("sc.exe did not finish in time.", ProfileApply.Clean(@"C:\Windows\System32\sc.exe did not finish in time."), "folders are left out");
            t.Equal("Access to the path 'history.json' is denied.", ProfileApply.Clean(@"Access to the path 'C:\Program Files\Some One\history.json' is denied."), "folders with spaces are left out");
            t.Equal(@"Could not write HKCU\Software\X.", ProfileApply.Clean(@"Could not write HKCU\Software\X."), "registry keys stay");
            t.Check(!ProfileApply.Clean("on " + Environment.MachineName + " now").Contains(Environment.MachineName), "the computer name is left out");
        }

        static void WholeCatalog(T t)
        {
            // Everything on (one of each set of alternatives), then everything off, in two passes each.
            var on = new List<string>();
            foreach (Tweak x in Catalog.All)
                if (x.ExclusiveGroup == null || Catalog.All.Last(o => o.ExclusiveGroup == x.ExclusiveGroup) == x) on.Add(x.Id); else on.Add("-" + x.Id);
            // Each power plan has its own values, so switching the plan and setting a value in it must happen in the right order.
            var sys = new MemorySystem { PowerPerPlan = true };
            sys.SeedCatalogDefaults();
            var rig = new Rig(t, sys, Catalog.All.ToArray());
            foreach (bool want in new[] { true, false })
            {
                string p = rig.Profile(want ? on.ToArray() : Catalog.All.Select(x => "-" + x.Id).ToArray());
                foreach (string scope in new[] { "machine", "user" })
                {
                    string what = "whole catalog " + (want ? "on" : "off") + ", " + scope;
                    int code = rig.Pass(scope, p);
                    string failed = string.Join("; ", ((System.Collections.ArrayList)rig.Json["tweaks"]).Cast<Dictionary<string, object>>().Where(r => (string)r["result"] == "failed").Select(r => r["id"] + ": " + r["message"]));
                    t.Check(code == 0, what + (failed.Length > 0 ? ": " + failed : ""));
                    t.Check(!rig.Writes.Any(w => w.Contains("HKCU") != (scope == "user")), what + ": writes only its own half");
                    rig.Pass(scope, p);
                    t.Equal(0, rig.Writes.Count, what + ": a second run writes nothing");
                }
            }
        }
    }
}
