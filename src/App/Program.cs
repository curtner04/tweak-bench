using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Windows;
using AppShared;
using TweakBench.Core;

namespace TweakBench.App
{
    /// <summary>Tiny file log (machine-local, next to the data folder). Never throws.</summary>
    public static class AppLog
    {
        static readonly object gate = new object();

        public static string FilePath { get { return Path.Combine(Paths.Logs, "tweakbench.log"); } }

        public static void Write(string level, string message, Exception ex = null)
        {
            try
            {
                lock (gate)
                {
                    Directory.CreateDirectory(Paths.Logs);
                    string file = FilePath;
                    try { if (File.Exists(file) && new FileInfo(file).Length > 512 * 1024) File.Move(file, file + ".old"); } catch (Exception) { try { File.Delete(file + ".old"); File.Move(file, file + ".old"); } catch (Exception) { } }
                    var sb = new StringBuilder();
                    sb.Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)).Append(' ').Append(level).Append(' ').AppendLine(message);
                    if (ex != null) sb.AppendLine(ex.ToString());
                    File.AppendAllText(file, sb.ToString(), new UTF8Encoding(false));
                }
            }
            catch (Exception) { }
        }

        public static void Info(string message) { Write("INFO ", message); }
        public static void Warn(string message) { Write("WARN ", message); }
        public static void Error(string message, Exception ex) { Write("ERROR", message, ex); }
    }

    public static class Program
    {
        const string MutexName = @"Local\TweakBench.App";
        const string ShowEventName = @"Local\TweakBench.App.Show";

        [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
        [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int state);
        [DllImport("kernel32.dll")] static extern bool AttachConsole(int processId);
        [DllImport("kernel32.dll")] static extern IntPtr GetStdHandle(int handle);
        [DllImport("kernel32.dll")] static extern bool SetStdHandle(int handle, IntPtr value);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern IntPtr CreateFile(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);

        [STAThread]
        public static int Main(string[] args)
        {
            try
            {
                if (args.Length > 0 && args[0] == "--version") { WriteOut(Release.Version); return 0; }
                if (args.Length > 0 && args[0] == "--changelog") { WriteOut(ReleaseNotes.Read()); return 0; }
                if (args.Length > 0 && args[0] == ProfileApply.Argument) return RunApplyProfile(args);
                if (args.Length > 0 && args[0] == "--audit") return RunAudit(args);
                if (args.Length > 0 && args[0] == "--event-report") return RunEventReport(args);
                if (args.Length > 0 && args[0] == "--diagnose") return RunDiagnose(args);
                if (args.Length > 0 && args[0] == TweakBench.Tools.GpuTest.Argument) return TweakBench.Tools.GpuTest.RunProcess(args, WriteOut);
                if (args.Length > 0 && args[0] == TweakBench.Tools.NetMonitorControl.Argument) return RunNetMonitor();
                if (args.Length > 0 && args[0] == TweakBench.Tools.ResourceRecorderControl.Argument) return RunResourceRecorder();
                if (args.Length > 0 && args[0] == TweakBench.Tools.ShareAgentControl.Argument) return RunShareAgent();
                if (args.Length > 0 && args[0] == "--resource-report") return RunResourceReport(args);
                if (args.Length > 0 && args[0] == "--network-check") return RunNetworkCheck(args);
                if (args.Length > 0 && args[0] == "--motherboard") return RunMotherboard(args);
                if (args.Length > 0 && args[0] == "--network-report") return RunNetworkReport(args);
                if (args.Length > 0 && args[0] == "--network-mark") return RunNetworkMark(args);
                if (args.Length > 0 && args[0] == "--network-bufferbloat") return RunNetworkLoad(args, false);
                if (args.Length > 0 && args[0] == "--network-burst") return RunNetworkLoad(args, true);
                if (args.Length > 0 && args[0] == "--render") return RunRender(args);

                bool fromRestart = args.Length == 3 && args[0] == AppRestart.Argument;
                bool fromElevation = args.Length == 3 && args[0] == "--elevated-after";
                if (fromRestart || fromElevation)
                {
                    // The old instance is closing: wait for it to finish before taking the instance mutex.
                    try { AppRestart.WaitForParent(args[1], args[2]); }
                    catch (ArgumentException) { /* the old process is already gone */ }
                    catch (InvalidOperationException ex) { AppLog.Warn("Restart handoff: " + ex.Message); }
                }
                bool noElevate = args.Contains("--no-elevate");

                Mutex mutex;
                try { mutex = new Mutex(false, MutexName); }
                catch (UnauthorizedAccessException)
                {
                    // An elevated copy owns the mutex: Tweak Bench is already running.
                    TellAlreadyRunning(true);
                    return 0;
                }

                using (mutex)
                {
                    if (!SingleInstance.TryAcquire(mutex, fromRestart || fromElevation ? 10000 : 0)) { TellAlreadyRunning(false); return 0; }
                    try
                    {
                        // The history and settings files belong to one program at a time, also across Windows sessions.
                        using (IDisposable data = HoldMutex(DataMutexName, fromRestart || fromElevation ? 10000 : 3000))
                        {
                            if (data == null)
                            {
                                MessageBox.Show("Tweak Bench is busy for this account: a profile is being applied in the background, or it is open in another Windows session. Try again in a moment.", "Tweak Bench", MessageBoxButton.OK, MessageBoxImage.Information);
                                return 0;
                            }
                            return RunApp(args, fromRestart || fromElevation, noElevate);
                        }
                    }
                    finally { try { mutex.ReleaseMutex(); } catch (Exception) { } }
                }
            }
            catch (Exception ex)
            {
                AppLog.Error("Could not start", ex);
                MessageBox.Show(ex.Message, "Tweak Bench could not start", MessageBoxButton.OK, MessageBoxImage.Error);
                return 1;
            }
        }

        // ------------------------------------------------------------------ normal start

        static int RunApp(string[] args, bool handedOver, bool noElevate)
        {
            if (SingleInstance.TransferWindowOpen())
                throw new IOException("Finish and close Export / import configuration before opening Tweak Bench.");

            AppSettings settings = LoadSettings();

            // Ask for administrator rights once, at the start (not when this copy was started by a restart or by the elevation itself).
            if (!handedOver && !noElevate && settings.AskForAdmin && !IsElevated())
            {
                string error;
                if (TryStartElevated(out error)) return 0;      // the elevated copy waits for this one to exit
                if (error != null) AppLog.Info("Continuing without administrator rights: " + error);
            }

            AppLog.Info("Tweak Bench " + Release.Version + " starting" + (IsElevated() ? " (administrator)" : ""));
            var app = new Application();
            bool showingError = false;
            app.DispatcherUnhandledException += (s, e) =>
            {
                AppLog.Error("Unhandled UI error", e.Exception);
                e.Handled = true;
                if (showingError) return;
                showingError = true;
                try { MessageBox.Show("Something unexpected went wrong:\n\n" + e.Exception.Message + "\n\nDetails were saved to " + AppLog.FilePath, "Tweak Bench", MessageBoxButton.OK, MessageBoxImage.Warning); }
                finally { showingError = false; }
            };
            AppDomain.CurrentDomain.UnhandledException += (s, e) => AppLog.Error("Unhandled error", e.ExceptionObject as Exception);

            var window = new AppWindow(new RealSystem(), settings, false);
            app.SessionEnding += (s, e) => window.EndSession();
            EventWaitHandle showRequest = null;
            RegisteredWaitHandle showWait = null;
            try
            {
                // A second launch sets this event so the running window comes forward.
                // Allow the same user's normal (not elevated) copy to set it: the default access of an elevated process is administrators only.
                var security = new EventWaitHandleSecurity();
                using (WindowsIdentity me = WindowsIdentity.GetCurrent())
                    security.AddAccessRule(new EventWaitHandleAccessRule(me.User, EventWaitHandleRights.Modify | EventWaitHandleRights.Synchronize, AccessControlType.Allow));
                bool created;
                showRequest = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName, out created, security);
                showWait = ThreadPool.RegisterWaitForSingleObject(showRequest, (state, timedOut) => window.BringForward(), null, Timeout.Infinite, false);
            }
            catch (Exception ex) { AppLog.Warn("Single-instance signal unavailable: " + ex.Message); }
            try { return app.Run(window.Window); }
            finally
            {
                if (showWait != null) showWait.Unregister(null);
                if (showRequest != null) showRequest.Dispose();
            }
        }

        static AppSettings LoadSettings()
        {
            try { return AppSettings.Load(); }
            catch (Exception ex)
            {
                // Never overwrite an unreadable settings file: keep a copy, start with defaults.
                AppLog.Error("Settings could not be read", ex);
                string kept = null;
                try
                {
                    kept = Paths.SettingsFile + ".unreadable-" + DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
                    // Move it aside (as the history store does) so the elevated copy that starts next does not meet the same file and show this message again.
                    try { File.Move(Paths.SettingsFile, kept); }
                    catch (Exception) { File.Copy(Paths.SettingsFile, kept, true); }
                }
                catch (Exception) { kept = null; }
                MessageBox.Show("Your Tweak Bench settings could not be read, so it starts with the default settings.\n\n" + ex.Message + (kept != null ? "\n\nThe unreadable file was kept as:\n" + kept : ""), "Tweak Bench", MessageBoxButton.OK, MessageBoxImage.Warning);
                return AppSettings.NewProfile();
            }
        }

        // ------------------------------------------------------------------ elevation

        public static bool IsElevated()
        {
            try
            {
                using (var identity = System.Security.Principal.WindowsIdentity.GetCurrent())
                    return new System.Security.Principal.WindowsPrincipal(identity).IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
            }
            catch (Exception) { return false; }
        }

        /// <summary>
        /// Starts a copy of Tweak Bench with administrator rights (Windows asks the user). The copy waits for this process to exit before
        /// it takes the instance mutex. Returns true when it started; false when it was declined (error is null) or could not start.
        /// </summary>
        public static bool TryStartElevated(out string error)
        {
            error = null;
            try
            {
                using (var current = Process.GetCurrentProcess())
                {
                    string exe = current.MainModule.FileName;
                    var start = new ProcessStartInfo(exe, "--elevated-after " + current.Id.ToString(CultureInfo.InvariantCulture) + " " + current.StartTime.ToUniversalTime().Ticks.ToString(CultureInfo.InvariantCulture))
                    {
                        UseShellExecute = true, Verb = "runas", WorkingDirectory = Path.GetDirectoryName(exe)
                    };
                    Process.Start(start).Dispose();
                    return true;
                }
            }
            catch (Win32Exception ex)
            {
                if (ex.NativeErrorCode != 1223) error = ex.Message;    // 1223: the user declined the Windows prompt
                return false;
            }
            catch (Exception ex) { error = ex.Message; return false; }
        }

        // ------------------------------------------------------------------ already running

        static void TellAlreadyRunning(bool elevatedOwner)
        {
            try
            {
                using (var request = EventWaitHandle.OpenExisting(ShowEventName, EventWaitHandleRights.Modify)) { request.Set(); return; }
            }
            catch (Exception) { /* the running copy is elevated, or older: fall back to its window */ }
            foreach (var p in Process.GetProcessesByName("Tweak Bench"))
                using (p)
                    if (p.Id != Process.GetCurrentProcess().Id && p.MainWindowHandle != IntPtr.Zero) { ShowWindow(p.MainWindowHandle, 9); SetForegroundWindow(p.MainWindowHandle); if (!elevatedOwner) return; }
            // Windows does not let a normal program bring an administrator program's window forward, so say where it is.
            if (elevatedOwner)
                MessageBox.Show("Tweak Bench is already open (running as administrator). Check the taskbar or system tray.", "Tweak Bench", MessageBoxButton.OK, MessageBoxImage.Information);
        }

        // ------------------------------------------------------------------ command-line modes

        /// <summary>One per data folder, seen from every Windows session ("Local\" names are not).</summary>
        static string DataMutexName { get { return @"Global\TweakBench.Data." + Paths.DataId; } }

        sealed class HeldMutex : IDisposable
        {
            readonly Mutex mutex;
            public HeldMutex(Mutex mutex) { this.mutex = mutex; }
            public void Dispose() { try { mutex.ReleaseMutex(); } catch (Exception) { } mutex.Dispose(); }
        }

        /// <summary>Takes a named mutex on this thread until disposed, or returns null when another program has it.</summary>
        static IDisposable HoldMutex(string name, int waitMs)
        {
            Mutex mutex;
            try { mutex = new Mutex(false, name); }
            catch (UnauthorizedAccessException) { return null; }     // an elevated copy owns it
            if (SingleInstance.TryAcquire(mutex, waitMs)) return new HeldMutex(mutex);
            mutex.Dispose();
            return null;
        }

        sealed class HeldPair : IDisposable
        {
            readonly IDisposable first, second;
            public HeldPair(IDisposable first, IDisposable second) { this.first = first; this.second = second; }
            public void Dispose() { second.Dispose(); first.Dispose(); }
        }

        /// <summary>The app's own locks, so its window cannot open (or be open) while a profile is applied. Null when they are taken.</summary>
        static IDisposable TakeAppLocks()
        {
            if (SingleInstance.TransferWindowOpen()) return null;    // Export / import is replacing the data folder
            IDisposable window = HoldMutex(MutexName, 0);
            if (window == null) return null;
            IDisposable data = null;
            try { data = HoldMutex(DataMutexName, 0); }
            finally { if (data == null) window.Dispose(); }
            return data == null ? null : new HeldPair(window, data);
        }

        /// <summary>
        /// --apply-profile FILE --scope machine|user [--dry-run] [--report FILE]: see <see cref="ProfileApply"/>. It never shows a message, asks
        /// for administrator rights or reads the app's settings, and it works as SYSTEM without a desktop.
        /// </summary>
        static int RunApplyProfile(string[] args)
        {
            try
            {
                return ProfileApply.Run(args, new ProfileApply.Host
                {
                    Version = Release.Version,
                    System = () => new RealSystem(),
                    IsServiceAccount = () =>
                    {
                        using (WindowsIdentity me = WindowsIdentity.GetCurrent())
                            return me.IsSystem || me.User.IsWellKnown(WellKnownSidType.LocalServiceSid) || me.User.IsWellKnown(WellKnownSidType.NetworkServiceSid);
                    },
                    IsOtherAccount = () => IsElevated() ? !TweakBench.Tools.LensCleanup.SameSessionUser() : SystemInfo.ExplorerOwnerDiffers(),
                    TakeLock = TakeAppLocks,
                    History = readOnly => readOnly ? HistoryStore.ReadOnly(Paths.HistoryFile) : HistoryStore.Load(),
                    Profiles = new ProfileStore(),
                    Output = WriteOut,
                    Log = (message, ex) => { if (ex != null) AppLog.Error(message, ex); else AppLog.Warn(message); },
                });
            }
            catch (Exception ex) { AppLog.Error("Could not apply the profile", ex); return ProfileApply.BadInput; }
        }

        static int RunAudit(string[] args)
        {
            string file = args.Length > 1 && !args[1].StartsWith("--", StringComparison.Ordinal) ? args[1] : null;
            if (file == null)
            {
                var sw = new StringWriter();
                Audit.Write(new RealSystem(), sw);
                WriteOut(sw.ToString().TrimEnd());
                return 0;
            }
            string folder = Path.GetDirectoryName(Path.GetFullPath(file));
            if (!string.IsNullOrEmpty(folder)) Directory.CreateDirectory(folder);
            using (var writer = new StreamWriter(file, false, new UTF8Encoding(false)))
                Audit.Write(new RealSystem(), writer);
            return 0;
        }

        /// <summary>--diagnose [--quick | --deep] [--gpu SECONDS] [--watch SECONDS] [file]: runs the diagnostic (or watches the graphics card) and writes the report as text.</summary>
        static int RunDiagnose(string[] args)
        {
            string file = null;
            bool quick = false, deep = false;
            int watch = 0, gpu = 0;
            for (int i = 1; i < args.Length; i++)
            {
                if (args[i] == "--quick") { quick = true; continue; }
                if (args[i] == "--deep") { deep = true; continue; }
                if (args[i] == "--gpu" && i + 1 < args.Length) { int.TryParse(args[++i], out gpu); continue; }
                if (args[i] == "--watch" && i + 1 < args.Length) { int.TryParse(args[++i], out watch); continue; }
                if (!args[i].StartsWith("--", StringComparison.Ordinal)) file = args[i];
            }
            var opts = new TweakBench.Tools.DiagOptions();
            if (quick) { opts.CpuSeconds = 5; opts.MemoryMb = 256; }
            if (deep) TweakBench.Tools.DiagPreset.Thorough.Fill(opts);
            if (gpu > 0) opts.GpuSeconds = gpu;
            opts.Exe = System.Reflection.Assembly.GetExecutingAssembly().Location;
            opts.System = new RealSystem();
            var report = watch > 0 ? TweakBench.Tools.Diagnostics.WatchGpu(watch, CancellationToken.None, null) : TweakBench.Tools.Diagnostics.Run(opts, null, CancellationToken.None);
            string text = report.Text("Tweak Bench " + Release.Version + (watch > 0 ? " graphics card watch" : " diagnostic"));
            if (file != null) File.WriteAllText(file, text, new UTF8Encoding(false)); else WriteOut(text);
            return report.Count(TweakBench.Tools.CheckStatus.Problem) > 0 ? 2 : 0;
        }

        /// <summary>--net-monitor: the background drop monitor (no window). It never shows a message: errors go to the log.</summary>
        static int RunNetMonitor()
        {
            try { return TweakBench.Tools.NetMonitor.Run(Release.Version); }
            catch (Exception ex) { AppLog.Error("Network monitor stopped", ex); return 1; }
        }

        /// <summary>--resource-recorder: the background resource recorder (no window). It never shows a message: errors go to the log.</summary>
        static int RunResourceRecorder()
        {
            try { return TweakBench.Tools.ResourceRecorder.Run(Release.Version); }
            catch (Exception ex) { AppLog.Error("Resource recorder stopped", ex); return 1; }
        }

        /// <summary>--share-agent: answers paired PCs on the local network (no window). It never shows a message: errors go to the log.</summary>
        static int RunShareAgent()
        {
            try { return TweakBench.Tools.ShareAgent.Run(Release.Version); }
            catch (Exception ex) { AppLog.Error("Sharing stopped", ex); return 1; }
        }

        /// <summary>
        /// --resource-report [--hours N] [--at "2026-12-07 15:02" [--minutes N]] [file]: what the resource recorder saw (read-only). --at looks at
        /// N minutes either side of a moment (default 10); otherwise the last N hours (default 24).
        /// </summary>
        static int RunResourceReport(string[] args)
        {
            double hours = 24, minutes = 10;
            DateTime? at = null;
            string file = null;
            for (int i = 1; i < args.Length; i++)
            {
                if (args[i] == "--hours" && i + 1 < args.Length) { double.TryParse(args[++i], NumberStyles.Float, CultureInfo.InvariantCulture, out hours); continue; }
                if (args[i] == "--minutes" && i + 1 < args.Length) { double.TryParse(args[++i], NumberStyles.Float, CultureInfo.InvariantCulture, out minutes); continue; }
                if (args[i] == "--at" && i + 1 < args.Length)
                {
                    DateTime t;
                    if (!DateTime.TryParse(args[++i], CultureInfo.CurrentCulture, DateTimeStyles.AssumeLocal, out t) && !DateTime.TryParse(args[i], CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out t))
                    { WriteOut("Could not read the time \"" + args[i] + "\"."); return 1; }
                    at = t;
                    continue;
                }
                if (!args[i].StartsWith("--", StringComparison.Ordinal)) file = args[i];
            }
            hours = Math.Max(0.1, Math.Min(24 * 400, hours));
            minutes = Math.Max(1, Math.Min(24 * 60, minutes));
            DateTime from = at.HasValue ? at.Value.AddMinutes(-minutes) : DateTime.Now.AddHours(-hours);
            DateTime to = at.HasValue ? at.Value.AddMinutes(minutes) : DateTime.Now;
            var records = TweakBench.Tools.ResourceLog.Read(from, to);
            string text = TweakBench.Tools.ResourceTimeline.Report(records, from, to, "Tweak Bench " + Release.Version + " resource report");
            if (at.HasValue)
            {
                var near = records.OrderBy(r => Math.Abs((r.Time - at.Value).TotalSeconds)).FirstOrDefault();
                if (near != null) text += Environment.NewLine + "Closest reading to " + at.Value.ToString("T", CultureInfo.CurrentCulture) + ":" + Environment.NewLine + string.Join(Environment.NewLine, TweakBench.Tools.ResourceTimeline.Describe(near));
            }
            WriteReport(text, file);
            return 0;
        }

        /// <summary>--network-check [file]: the Network health page's check as text (read-only). Exit code 2 when a problem was found.</summary>
        static int RunNetworkCheck(string[] args)
        {
            string file = args.Skip(1).FirstOrDefault(a => !a.StartsWith("--", StringComparison.Ordinal));
            var report = TweakBench.Tools.NetworkCheck.Run(7, null, CancellationToken.None);
            WriteReport(report.Text("Tweak Bench " + Release.Version + " network check"), file);
            return report.Count(TweakBench.Tools.CheckStatus.Problem) > 0 ? 2 : 0;
        }

        /// <summary>--motherboard [file]: what is in each slot, as text (read-only, no serial numbers). Exit code 2 when something could not be read.</summary>
        static int RunMotherboard(string[] args)
        {
            string file = args.Skip(1).FirstOrDefault(a => !a.StartsWith("--", StringComparison.Ordinal));
            var view = TweakBench.Tools.BoardMap.Resolve(TweakBench.Tools.BoardReader.Read(new RealSystem()));
            try { TweakBench.Tools.RearPorts.Resolve(view, AppSettings.Load().RearPorts); }
            catch (IOException) { } // without the person's own corrections
            WriteReport(TweakBench.Tools.BoardMap.Report(view, "Tweak Bench " + Release.Version + " motherboard map"), file);
            return view.Snapshot.Problems.Count > 0 ? 2 : 0;
        }

        /// <summary>--network-report [--days N] [--all] [file]: what the drop monitor recorded, with likely causes (read-only). Counts from the latest fresh start unless --all.</summary>
        static int RunNetworkReport(string[] args)
        {
            int days = 7;
            bool all = false;
            string file = null;
            for (int i = 1; i < args.Length; i++)
            {
                if (args[i] == "--days" && i + 1 < args.Length) { int.TryParse(args[++i], out days); continue; }
                if (args[i] == "--all") { all = true; continue; }
                if (!args[i].StartsWith("--", StringComparison.Ordinal)) file = args[i];
            }
            if (days < 1) days = 1;
            DateTime now = DateTime.Now, from = now.AddDays(-days);
            System.Collections.Generic.List<TweakBench.Tools.NetDrop> shownDrops;
            System.Collections.Generic.List<TweakBench.Tools.NetMinute> shownMinutes;
            DateTime start;
            var report = TweakBench.Tools.NetFresh.Report(TweakBench.Tools.NetMonitorLog.ReadDrops(from), TweakBench.Tools.NetMonitorLog.ReadMinutes(from), TweakBench.Tools.NetMarks.Read(),
                TweakBench.Tools.NetCompare.FromLogs(now), from, now, all, out shownDrops, out shownMinutes, out start);
            WriteReport(report.Text("Tweak Bench " + Release.Version + " network drop report, last " + days + " day(s)"), file);
            return 0;
        }

        /// <summary>--network-bufferbloat [file] / --network-burst [N] [file]: the stress tests as text. They send real traffic. Exit code 2 when a problem was found.</summary>
        static int RunNetworkLoad(string[] args, bool burst)
        {
            int n = 500;
            string file = null;
            for (int i = 1; i < args.Length; i++)
            {
                int v;
                if (burst && int.TryParse(args[i], out v)) { n = Math.Max(10, Math.Min(4000, v)); continue; }
                if (!args[i].StartsWith("--", StringComparison.Ordinal)) file = args[i];
            }
            DateTime started = DateTime.Now;
            var clock = Stopwatch.StartNew();
            var report = burst ? TweakBench.Tools.BurstTest.Report(TweakBench.Tools.BurstTest.Run(n, null, CancellationToken.None), started, clock.Elapsed)
                : TweakBench.Tools.BloatTest.Report(TweakBench.Tools.BloatTest.Run(null, CancellationToken.None), started, clock.Elapsed);
            WriteReport(report.Text("Tweak Bench " + Release.Version + (burst ? " connection burst test" : " bufferbloat test")), file);
            return report.Count(TweakBench.Tools.CheckStatus.Problem) > 0 ? 2 : 0;
        }

        /// <summary>
        /// --network-mark "what changed" [--at "2026-12-01 12:30"] [--fresh]: records a change for the before-and-after comparison; --fresh also starts
        /// the drop report and counts afresh from it (text optional then). No text and no --fresh lists the marks.
        /// </summary>
        static int RunNetworkMark(string[] args)
        {
            string text = null;
            bool fresh = false;
            DateTime at = DateTime.Now;
            for (int i = 1; i < args.Length; i++)
            {
                if (args[i] == "--fresh") { fresh = true; continue; }
                if (args[i] == "--at" && i + 1 < args.Length)
                {
                    if (!DateTime.TryParse(args[++i], System.Globalization.CultureInfo.CurrentCulture, System.Globalization.DateTimeStyles.AssumeLocal, out at)
                        && !DateTime.TryParse(args[i], System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeLocal, out at))
                    { WriteOut("Could not read the time \"" + args[i] + "\"."); return 1; }
                    continue;
                }
                if (!args[i].StartsWith("--", StringComparison.Ordinal)) text = args[i];
            }
            if (text != null || fresh)
            {
                if (at > DateTime.Now.AddMinutes(1)) { WriteOut("The time is in the future."); return 1; }
                var mark = TweakBench.Tools.NetMarks.Add(at, text, fresh);
                WriteOut((fresh ? "Started fresh" : "Marked") + " \"" + mark.Text + "\" at " + mark.Time.ToString("g", System.Globalization.CultureInfo.CurrentCulture) + ".");
            }
            var marks = TweakBench.Tools.NetMarks.Read();
            WriteOut(marks.Count == 0 ? "No marks." : string.Join(Environment.NewLine, marks.Select(m => m.Time.ToString("g", System.Globalization.CultureInfo.CurrentCulture) + "  " + m.Text + (m.Fresh ? "  (fresh start)" : ""))));
            return 0;
        }

        static void WriteReport(string text, string file)
        {
            if (file == null) { WriteOut(text); return; }
            string folder = Path.GetDirectoryName(Path.GetFullPath(file));
            if (!string.IsNullOrEmpty(folder)) Directory.CreateDirectory(folder);
            File.WriteAllText(file, text, new UTF8Encoding(false));
        }

        /// <summary>--event-report [--days N] [file]: the Event viewer's "What matters" report for this PC as text (read-only).</summary>
        static int RunEventReport(string[] args)
        {
            int days = 7;
            string file = null;
            for (int i = 1; i < args.Length; i++)
            {
                if (args[i] == "--days" && i + 1 < args.Length) { int.TryParse(args[++i], out days); continue; }
                if (!args[i].StartsWith("--", StringComparison.Ordinal)) file = args[i];
            }
            if (days < 1) days = 1;
            DateTime now = DateTime.Now, from = now.AddDays(-days);
            var read = TweakBench.Tools.EventLogSource.Read(from, false, TweakBench.Tools.EventsLimits.AnalysisPerLog, true, CancellationToken.None);
            var analysis = TweakBench.Tools.EventAnalyzer.Analyze(read.Events, from, now, TweakBench.Tools.PcFacts.Read());
            string text = TweakBench.Tools.EventReport.Text(analysis, "Tweak Bench " + Release.Version + " event report", read.Problems)
                + Environment.NewLine + "(Read in " + read.Took.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture) + " s.)";
            if (file == null) { WriteOut(text); return 0; }
            string folder = Path.GetDirectoryName(Path.GetFullPath(file));
            if (!string.IsNullOrEmpty(folder)) Directory.CreateDirectory(folder);
            File.WriteAllText(file, text, new UTF8Encoding(false));
            return 0;
        }

        static int RunRender(string[] args)
        {
            int at = Array.IndexOf(args, "--render");
            string folder = at + 1 < args.Length && !args[at + 1].StartsWith("--", StringComparison.Ordinal) ? args[at + 1] : Path.Combine(Path.GetTempPath(), "TweakBench-shots");
            string theme = "dark";
            int t = Array.IndexOf(args, "--theme");
            if (t >= 0 && t + 1 < args.Length && (args[t + 1] == "light" || args[t + 1] == "dark")) theme = args[t + 1];
            try { return Renderer.Run(folder, theme, WriteOut); }
            catch (Exception ex)
            {
                WriteOut("Rendering failed: " + ex);
                return 1;
            }
        }

        /// <summary>
        /// This is a GUI-subsystem exe, so --version, --changelog and --audit attach to the parent terminal's console
        /// (unless the output is already redirected to a file or pipe) to print where the user can see it.
        /// </summary>
        public static void WriteOut(string text)
        {
            IntPtr handle = GetStdHandle(-11);
            if (handle == IntPtr.Zero || handle == new IntPtr(-1))
            {
                if (AttachConsole(-1))
                {
                    // GENERIC_WRITE, FILE_SHARE_WRITE, OPEN_EXISTING
                    IntPtr console = CreateFile("CONOUT$", 0x40000000, 2, IntPtr.Zero, 3, 0, IntPtr.Zero);
                    if (console != new IntPtr(-1)) SetStdHandle(-11, console);
                }
            }
            Console.Out.WriteLine(text);
            Console.Out.Flush();
        }
    }
}
