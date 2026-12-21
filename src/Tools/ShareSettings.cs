using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using Microsoft.Win32;
using TweakBench.Core;

namespace TweakBench.Tools
{
    /// <summary>What a PC tells its paired PCs: each tweak's state there, and hardware-specific settings that are shown but never copied.</summary>
    public sealed class ShareSnapshot
    {
        public int Schema = 1;
        public string Id = "", Name = "", Version = "", Windows = "", CreatedUtc = "";
        public List<ShareTweak> Tweaks = new List<ShareTweak>();
        public List<ShareHardwareItem> Hardware = new List<ShareHardwareItem>();
    }

    public sealed class ShareTweak
    {
        public string Id = "";
        /// <summary>on, off, partly, unavailable, unknown.</summary>
        public string State = "";
        /// <summary>Tweak Bench changed it on that PC (its history touched it), rather than it being Windows' own setting there.</summary>
        public bool ByTweakBench;
    }

    /// <summary>A setting tied to that PC's parts (GPU power limits): shown for information, never offered to copy.</summary>
    public sealed class ShareHardwareItem
    {
        public string Title = "", Detail = "";
    }

    public static class ShareSnapshots
    {
        public static string StateText(TweakState s)
        {
            switch (s)
            {
                case TweakState.On: return "on";
                case TweakState.Off: return "off";
                case TweakState.Partial: return "partly";
                case TweakState.Unavailable: return "unavailable";
                default: return "unknown";
            }
        }

        /// <summary>This PC's settings, read-only. <paramref name="hardware"/> may be null.</summary>
        public static ShareSnapshot Build(Engine engine, IEnumerable<Tweak> tweaks, string id, string name, string version, string windows, IEnumerable<ShareHardwareItem> hardware)
        {
            var touched = new HashSet<string>(AutoProfile.Touched(engine));
            var snap = new ShareSnapshot
            {
                Id = id ?? "", Name = name ?? "", Version = version ?? "", Windows = windows ?? "",
                CreatedUtc = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture),
            };
            foreach (Tweak t in tweaks)
            {
                TweakState st;
                try { st = engine.Status(t).State; } catch (Exception) { st = TweakState.Unknown; }
                snap.Tweaks.Add(new ShareTweak { Id = t.Id, State = StateText(st), ByTweakBench = touched.Contains(t.Id) });
            }
            if (hardware != null) snap.Hardware.AddRange(hardware);
            return snap;
        }

        /// <summary>GPU power limits below default (hardware-specific: card names and watts). Never throws.</summary>
        public static List<ShareHardwareItem> Hardware(ISystem sys)
        {
            var list = new List<ShareHardwareItem>();
            try
            {
                string smi = GpuPower.FindSmi();
                if (smi == null) return list;
                GpuPowerState g = GpuPower.Read(sys, smi, new string[0]);
                foreach (GpuPowerInfo c in g.Cards.Where(c => c.IsLimited))
                {
                    string again = g.Startup.ContainsKey(c.Uuid) ? ", set again at every start" : "";
                    list.Add(new ShareHardwareItem { Title = "GPU power limit: " + c.Name, Detail = GpuPower.W(c.LimitW) + " (default " + GpuPower.W(c.DefaultW) + again + ")" });
                }
            }
            catch (Exception) { }
            return list;
        }

        public static string WindowsText(ISystem sys)
        {
            try
            {
                SystemInfo info = SystemInfo.Read(sys);
                return (info.ProductName + " " + info.DisplayVersion).Trim() + " (build " + info.Build + ")";
            }
            catch (Exception) { return Engine.BuildText(sys.Build); }
        }

        /// <summary>A believable other PC for screenshots: most of this catalog's "basics" on, some by Tweak Bench, one hardware item.</summary>
        public static ShareSnapshot Demo(IList<Tweak> all, Func<Tweak, TweakState> here)
        {
            var snap = new ShareSnapshot { Id = "0123456789abcdef0123456789abcdef", Name = "STUDIO-PC", Version = "1.20.0", Windows = "Windows 11 Pro 25H2 (build 26200)", CreatedUtc = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture) };
            int i = 0;
            foreach (Tweak t in all)
            {
                TweakState h = here(t);
                bool on = h == TweakState.On;
                bool by = false;
                if (i % 7 == 1 || (t.Recommended && i % 3 == 0)) { on = !on; by = true; }
                if (t.Id == "performance.turn-off-hibernation" || t.Id == "performance.ultimate-power-plan") { on = h != TweakState.On; by = true; }
                snap.Tweaks.Add(new ShareTweak { Id = t.Id, State = on ? "on" : "off", ByTweakBench = by });
                i++;
            }
            snap.Hardware.Add(new ShareHardwareItem { Title = "GPU power limit: NVIDIA GeForce RTX 5090", Detail = "400 W (default 600 W, set again at every start)" });
            return snap;
        }
    }

    /// <summary>Tweaks that depend on what the PC is (laptop or desktop, its parts and devices): shown, but never ticked for you.</summary>
    public static class ShareHardware
    {
        static readonly Dictionary<string, string> Notes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "performance.ultimate-power-plan", "Depends on the PC: a power plan for a desktop costs a laptop battery life." },
            { "performance.high-power-plan", "Depends on the PC: a power plan for a desktop costs a laptop battery life." },
            { "performance.turn-off-hibernation", "Depends on the PC: laptops often rely on hibernate." },
            { "performance.never-sleep-plugged-in", "Depends on what this PC is for." },
            { "performance.usb-suspend-off", "Depends on this PC's USB devices." },
            { "performance.gpu-scheduling", "Depends on this PC's graphics card and driver." },
            { "performance.power-throttling-off", "Depends on the PC: it costs a laptop battery life." },
            { "services.print-spooler-off", "Turns off printing: only if this PC never prints." },
        };

        /// <summary>Why the tweak depends on the PC, or null.</summary>
        public static string Note(string id)
        {
            string n;
            return id != null && Notes.TryGetValue(id, out n) ? n : null;
        }
    }

    /// <summary>One setting that differs between the other PC and this one.</summary>
    public sealed class ShareDiff
    {
        public Tweak Tweak;
        /// <summary>The other PC has it on (so copying turns it on here).</summary>
        public bool TurnOn;
        public TweakState Here;
        public bool ByTweakBench;
        /// <summary>Hardware-specific: shown, never ticked for you.</summary>
        public bool Hardware;
        public bool CanApply;
        /// <summary>Ticked when the list opens.</summary>
        public bool Suggested;
        public string Note = "";
    }

    public sealed class ShareComparison
    {
        public ShareSnapshot Theirs;
        public List<ShareDiff> Diffs = new List<ShareDiff>();
        /// <summary>Settings that are the same on both PCs.</summary>
        public int Same;
        /// <summary>Settings the other PC's (newer) Tweak Bench has that this one does not know.</summary>
        public int NotHere;
        /// <summary>Settings the other PC could not read or that do not apply there.</summary>
        public int NotThere;

        /// <summary>The plan for the ticked differences: turning off first, then on (so alternatives swap cleanly).</summary>
        public static List<PlanItem> Plan(IEnumerable<ShareDiff> picked)
        {
            var list = picked.Where(d => d.CanApply).ToList();
            return list.Where(d => !d.TurnOn).Concat(list.Where(d => d.TurnOn)).Select(d => new PlanItem(d.Tweak, d.TurnOn)).ToList();
        }

        /// <summary>A normal profile of the ticked settings (Review & apply later, Export, or another tool such as Muster).</summary>
        public Profile ToProfile(string name, IEnumerable<ShareDiff> picked)
        {
            return new Profile
            {
                Name = name,
                CreatedUtc = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture),
                Machine = Theirs == null ? "" : Theirs.Name,
                Tweaks = picked.Where(d => d.CanApply).Select(d => new ProfileItem { Id = d.Tweak.Id, On = d.TurnOn }).ToList(),
            };
        }
    }

    public static class ShareCompare
    {
        /// <summary>The other PC's settings against this PC's (pure). <paramref name="here"/> gives this PC's status of a tweak (null = unknown).</summary>
        public static ShareComparison Compare(ShareSnapshot theirs, Func<string, Tweak> find, Func<Tweak, TweakStatus> here)
        {
            var c = new ShareComparison { Theirs = theirs };
            string them = string.IsNullOrEmpty(theirs.Name) ? "the other PC" : theirs.Name;
            foreach (ShareTweak st in theirs.Tweaks ?? new List<ShareTweak>())
            {
                if (st == null) continue;
                bool theirOn;
                if (st.State == "on") theirOn = true;
                else if (st.State == "off") theirOn = false;
                else { c.NotThere++; continue; }
                Tweak t = find(st.Id);
                if (t == null) { c.NotHere++; continue; }
                TweakStatus hs = null;
                try { hs = here(t); } catch (Exception) { }
                TweakState h = hs == null ? TweakState.Unknown : hs.State;
                if ((h == TweakState.On && theirOn) || (h == TweakState.Off && !theirOn)) { c.Same++; continue; }

                var d = new ShareDiff { Tweak = t, TurnOn = theirOn, Here = h, ByTweakBench = st.ByTweakBench, CanApply = true };
                string hw = ShareHardware.Note(t.Id);
                if (h == TweakState.Unavailable)
                {
                    d.CanApply = false;
                    d.Note = "Not available on this PC" + (hs != null && !string.IsNullOrEmpty(hs.Reason) ? ": " + hs.Reason.TrimEnd('.') : "") + ".";
                }
                else if (hw != null) { d.Hardware = true; d.Note = hw; }
                else if (h == TweakState.Unknown) d.Note = "This PC's setting could not be read.";
                else if (!st.ByTweakBench) d.Note = "Tweak Bench did not change this on " + them + ": it is Windows' own setting there.";
                d.Suggested = d.CanApply && !d.Hardware && d.ByTweakBench && h != TweakState.Unknown;
                c.Diffs.Add(d);
            }
            // Suggested first, then the rest; the other PC's (catalog) order within each.
            c.Diffs = c.Diffs.Select((d, i) => new { d, i }).OrderBy(x => x.d.Suggested ? 0 : x.d.CanApply ? 1 : 2).ThenBy(x => x.i).Select(x => x.d).ToList();
            return c;
        }
    }

    /// <summary>The inbound Windows Firewall rules the agent needs (program-bound, local subnet, private and domain networks).</summary>
    public static class ShareFirewall
    {
        public const string RuleTcp = "Tweak Bench sharing (TCP)", RuleUdp = "Tweak Bench sharing (UDP)";
        static string Netsh { get { return ProcessRunner.System32("netsh.exe"); } }

        public static string AddArgs(string rule, string protocol, string exe)
        {
            return "advfirewall firewall add rule name=" + Cmd.Arg(rule) + " dir=in action=allow program=" + Cmd.Arg(exe) + " protocol=" + protocol
                + " localport=" + ShareNet.Port.ToString(CultureInfo.InvariantCulture) + " remoteip=localsubnet profile=private,domain enable=yes";
        }

        public static string ShowArgs(string rule) { return "advfirewall firewall show rule name=" + Cmd.Arg(rule); }
        public static string DeleteArgs(string rule) { return "advfirewall firewall delete rule name=" + Cmd.Arg(rule); }

        /// <summary>Both rules exist (netsh answers 0 when a rule by that name exists). Read-only.</summary>
        public static bool Exists(ISystem sys)
        {
            try { return sys.Run(Netsh, ShowArgs(RuleTcp), 15000).Ok && sys.Run(Netsh, ShowArgs(RuleUdp), 15000).Ok; }
            catch (Exception) { return false; }
        }

        /// <summary>Replaces both rules so they point at <paramref name="exe"/> (administrator). Returns null, or what went wrong.</summary>
        public static string Allow(ISystem sys, string exe)
        {
            try
            {
                foreach (string rule in new[] { RuleTcp, RuleUdp }) sys.Run(Netsh, DeleteArgs(rule), 15000);
                ProcessResult a = sys.Run(Netsh, AddArgs(RuleTcp, "TCP", exe), 15000);
                ProcessResult b = sys.Run(Netsh, AddArgs(RuleUdp, "UDP", exe), 15000);
                if (a.Ok && b.Ok) return null;
                ProcessResult bad = a.Ok ? b : a;
                string text = (bad.Combined ?? "").Trim();
                return "Windows Firewall did not take the rule" + (text.Length > 0 ? ": " + text : " (exit code " + bad.ExitCode + ").");
            }
            catch (Exception ex) { return ex.Message; }
        }

        /// <summary>Removes both rules (administrator). Quiet when they are missing.</summary>
        public static void Remove(ISystem sys)
        {
            foreach (string rule in new[] { RuleTcp, RuleUdp })
            {
                try { sys.Run(Netsh, DeleteArgs(rule), 15000); } catch (Exception) { }
            }
        }

        public const string PublicNetworksScript = "Get-NetConnectionProfile | Where-Object { $_.NetworkCategory -eq 'Public' } | ForEach-Object { $_.InterfaceAlias }";

        /// <summary>Connected adapters Windows treats as a public network (sharing is blocked there). Read-only.</summary>
        public static List<string> PublicNetworks(ISystem sys)
        {
            try
            {
                ProcessResult r = sys.Run(ProcessRunner.PowerShell, ProcessRunner.PowerShellArgs(PublicNetworksScript), 20000);
                if (!r.Ok) return new List<string>();
                return (r.Output ?? "").Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).Select(s => s.Trim()).Where(s => s.Length > 0).Distinct().ToList();
            }
            catch (Exception) { return new List<string>(); }
        }
    }

    /// <summary>What the running agent writes for the page (sharing\status.json).</summary>
    public sealed class ShareAgentStatus
    {
        public int Pid, Port;
        public string Version = "", ExePath = "", StartedText = "", UpdatedText = "";
        /// <summary>listening, waiting (the port could not be opened yet), stopped.</summary>
        public string State = "listening";
        public string LastError = "", LastAskedBy = "", LastAskedText = "";
        [ScriptIgnore] public DateTime Updated { get { return NetMonitorLog.ParseTime(UpdatedText); } }
        [ScriptIgnore] public DateTime LastAsked { get { return NetMonitorLog.ParseTime(LastAskedText); } }

        public static string FilePath { get { return Path.Combine(SharePaths.Folder, "status.json"); } }

        public static ShareAgentStatus Read()
        {
            try
            {
                string text = AtomicFile.ReadAllTextOrNull(FilePath);
                return text == null ? null : Json.Deserialize<ShareAgentStatus>(text);
            }
            catch (Exception) { return null; }
        }
    }

    /// <summary>A small log of what other PCs asked (sharing\sharing.log, at most about 256 KB). Never throws.</summary>
    public static class ShareLog
    {
        static readonly object gate = new object();

        public static string FilePath { get { return Path.Combine(SharePaths.Folder, "sharing.log"); } }

        public static void Write(string line)
        {
            try
            {
                lock (gate)
                {
                    string file = FilePath;
                    Directory.CreateDirectory(Path.GetDirectoryName(file));
                    if (File.Exists(file) && new FileInfo(file).Length > 256 * 1024) { File.Delete(file + ".old"); File.Move(file, file + ".old"); }
                    File.AppendAllText(file, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + " " + line + Environment.NewLine, new UTF8Encoding(false));
                }
            }
            catch (Exception) { }
        }
    }

    /// <summary>
    /// Starts, stops and registers the sharing agent ("Tweak Bench.exe --share-agent": no window, normal rights, one copy, a HKCU Run value so
    /// it starts at sign-in). Mirrors the network monitor's control.
    /// </summary>
    public static class ShareAgentControl
    {
        public const string Argument = "--share-agent", RunValueName = "Tweak Bench Sharing";
        public static string MutexName { get { return @"Local\TweakBench.Sharing" + NetMonitorControl.Suffix(); } }
        public static string QuitEventName { get { return @"Local\TweakBench.Sharing" + NetMonitorControl.Suffix() + ".Quit"; } }
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

        public static bool IsRunning()
        {
            try { using (Mutex.OpenExisting(MutexName, MutexRights.Synchronize)) return true; }
            catch (WaitHandleCannotBeOpenedException) { return false; }
            catch (UnauthorizedAccessException) { return true; }
            catch (Exception) { return false; }
        }

        /// <summary>Asks the agent to finish and waits up to <paramref name="waitMs"/>. True when it is gone.</summary>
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
            error = "Sharing could not be started" + (how.Length > 0 ? " (" + how + ")" : "") + ".";
            return false;
        }

        /// <summary>On: the sign-in entry points at this exe and this version runs. Off: the entry is removed and the agent stopped.</summary>
        public static bool Sync(bool want, string appExe, string version, out string error)
        {
            error = "";
            try
            {
                if (!want)
                {
                    UnregisterStartup();
                    if (!Quit(5000)) { error = "Sharing is still closing."; return false; }
                    return true;
                }
                if (!string.Equals(StartupCommand(), Command(appExe), StringComparison.OrdinalIgnoreCase)) RegisterStartup(appExe);
                if (IsRunning())
                {
                    var st = ShareAgentStatus.Read();
                    bool old = st != null && (st.Version != version || (st.ExePath.Length > 0 && !SamePath(st.ExePath, appExe)));
                    if (!old) return true;
                    if (!Quit(5000)) { error = "The older sharing service did not close. Sign out and in again to update it."; return false; }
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
    /// The background agent: answers discovery and paired PCs on port 47630. Reads this PC's settings only when a paired PC asks (at most once a
    /// minute); changes nothing on this PC except its own files in the sharing folder.
    /// </summary>
    public static class ShareAgent
    {
        public const int StatusEverySeconds = 15, RetrySeconds = 60, SnapshotSeconds = 60;

        public static int Run(string version)
        {
            bool created;
            using (Mutex mutex = ShareAgentControl.CreateMutex(out created))
            {
                if (!created) return 0;
                try
                {
                    using (EventWaitHandle quit = ShareAgentControl.CreateQuitEvent())
                        Loop(version, quit);
                }
                finally { try { mutex.ReleaseMutex(); } catch (Exception) { } }
            }
            return 0;
        }

        static void Loop(string version, WaitHandle quit)
        {
            string folder = SharePaths.Folder;
            var status = new ShareAgentStatus { Pid = Process.GetCurrentProcess().Id, Version = version ?? "", StartedText = NetMonitorLog.Stamp(DateTime.Now), State = "waiting" };
            try { status.ExePath = Process.GetCurrentProcess().MainModule.FileName; } catch (Exception) { }
            ISystem sys = new RealSystem();
            object gate = new object();
            ShareSnapshot cached = null;
            DateTime cachedAt = DateTime.MinValue;
            Func<ShareSnapshot> snapshot = () =>
            {
                lock (gate)
                {
                    if (cached != null && DateTime.UtcNow - cachedAt < TimeSpan.FromSeconds(SnapshotSeconds)) return cached;
                    var engine = new Engine(sys, HistoryStore.ReadOnly(Paths.HistoryFile));
                    var me = ShareIdentity.Load(folder, engine.MachineId);
                    cached = ShareSnapshots.Build(engine, Catalog.All, me.Id, Environment.MachineName, version, ShareSnapshots.WindowsText(sys), ShareSnapshots.Hardware(sys));
                    cachedAt = DateTime.UtcNow;
                    return cached;
                }
            };

            ShareServer server = null;
            DateTime nextTry = DateTime.MinValue, nextStatus = DateTime.MinValue;
            ShareLog.Write("Sharing " + version + " started.");
            while (true)
            {
                DateTime now = DateTime.Now;
                if (server == null && now >= nextTry)
                {
                    try
                    {
                        var me = ShareIdentity.Load(folder, Engine.ReadMachineId(sys));
                        server = new ShareServer(folder, me) { Version = version ?? "", Snapshot = snapshot, Log = ShareLog.Write };
                        server.Start(IPAddress.Any, ShareNet.Port, true);
                        status.State = "listening"; status.Port = server.Port; status.LastError = "";
                        nextStatus = DateTime.MinValue;
                    }
                    catch (Exception ex)
                    {
                        if (server != null) server.Dispose();
                        server = null;
                        status.State = "waiting";
                        status.LastError = "Port " + ShareNet.Port + " could not be opened (" + ex.Message + "). Trying again every minute.";
                        nextTry = now.AddSeconds(RetrySeconds);
                        nextStatus = DateTime.MinValue;
                    }
                }
                if (now >= nextStatus)
                {
                    status.UpdatedText = NetMonitorLog.Stamp(now);
                    if (server != null && server.LastAsked != DateTime.MinValue) { status.LastAskedBy = server.LastAskedBy; status.LastAskedText = NetMonitorLog.Stamp(server.LastAsked); }
                    try { AtomicFile.WriteAllText(ShareAgentStatus.FilePath, Json.Serialize(status)); } catch (Exception) { }
                    nextStatus = now.AddSeconds(StatusEverySeconds);
                }
                if (quit.WaitOne(1000)) break;
            }
            if (server != null) server.Dispose();
            status.State = "stopped";
            status.UpdatedText = NetMonitorLog.Stamp(DateTime.Now);
            try { AtomicFile.WriteAllText(ShareAgentStatus.FilePath, Json.Serialize(status)); } catch (Exception) { }
            ShareLog.Write("Sharing stopped.");
        }
    }
}
