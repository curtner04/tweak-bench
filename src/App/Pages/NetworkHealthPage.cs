using System;
using System.Globalization;
using System.Diagnostics;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using TweakBench.Core;
using TweakBench.Tools;

namespace TweakBench.App
{
    /// <summary>
    /// Network health: "Check my network" tests each step to the internet (this PC's adapter and Wi-Fi, the router, the internet, DNS) and
    /// reads Windows' network events; the drop monitor ("Tweak Bench.exe --net-monitor", no window) records every drop with where it
    /// happened, also while Tweak Bench is closed. Read-only apart from the monitor's own log files and its sign-in entry.
    /// </summary>
    public sealed class NetworkHealthPage : PageBase
    {
        static readonly int[] ReportDays = { 1, 7, 30 };

        DiagReport report;
        string reportTitle = "network check";
        bool running;
        CancellationTokenSource cts;

        Button checkButton, stopButton, copyButton, reportButton, folderButton, dnsButton, markButton, freshButton, bloatButton, burstButton;
        /// <summary>True after Show earlier drops: the drop report ignores the fresh start until Hide earlier drops.</summary>
        bool showEarlier;
        CheckBox freshBox;
        readonly StackPanel freshLine = new StackPanel { Orientation = Orientation.Horizontal, Visibility = Visibility.Collapsed, Margin = new Thickness(0, 2, 0, 0) };
        ComboBox burstBox;
        CheckBox dropAlertBox, patternAlertBox;
        TrayNotifier testNotifier;
        readonly StackPanel markPanel = new StackPanel { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 6, 0, 0) };
        CheckBox monitorBox;
        ComboBox rangeBox;
        Border pillHost;
        TextBlock monitorText;
        ProgressBar bar;
        TextBlock progressText;
        readonly StackPanel results = new StackPanel();
        readonly StackPanel chartHost = new StackPanel();
        readonly StackPanel tabHost = new StackPanel();

        /// <summary>A result the page keeps: the latest network check, drop report and stress tests, so each can be shown again or hidden.</summary>
        sealed class ShownResult
        {
            public string Key, Label, Title, Progress;
            public DiagReport Report;
            public Action Charts;
        }
        readonly List<ShownResult> shown = new List<ShownResult>();
        ShownResult current;
        readonly DispatcherTimer timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        bool syncing, refreshing;

        public NetworkHealthPage(UiContext ctx) : base(ctx) { }

        public override string Id { get { return "network-health"; } }
        public override string Title { get { return "Network health"; } }
        public override string Subtitle { get { return "Find out why your connection drops or lags, and keep a log of drops with their likely cause."; } }
        public override string Glyph { get { return ""; } }

        public static string AppExePath { get { return NotificationPanel.AppExePath; } }

        /// <summary>Called once when Tweak Bench opens: when the monitor is wanted, makes sure this version runs it. Quiet unless something fails.</summary>
        public static void EnsureOnStart(UiContext ctx)
        {
            if (ctx.IsDemo || !ctx.Settings.NetworkMonitor) return;
            Task.Run(() =>
            {
                string error;
                if (!NetMonitorControl.Sync(true, AppExePath, Release.Version, out error) && error.Length > 0) ctx.SetStatus("Network monitor: " + error, true);
            });
        }

        protected override FrameworkElement Build()
        {
            var root = new StackPanel();
            var intro = Ui.Para("Check my network takes about 15 seconds. It tests each step separately (this PC's connection and Wi-Fi, your router, the internet and DNS) so a problem can be pinned to one of them, reads what Windows logged about the network in the last 7 days, and says what to do. It changes nothing.", "Muted", 13);
            intro.Margin = new Thickness(0, 0, 0, 10);
            root.Children.Add(intro);

            checkButton = Ui.IconButton("", "Check my network", StartCheck, "Primary", "Test the connection step by step");
            stopButton = Ui.IconButton("", "Stop", Stop, "Ghost", "Stop the check");
            copyButton = Ui.IconButton("", "Copy report", Copy, "Ghost", "Copy the results as text, for example to send to your internet provider");
            dnsButton = Ui.IconButton("", "Choose DNS…", () => Ctx.Navigate("network"), "Ghost", "Open the DNS chooser on the Network page");
            root.Children.Add(ToolsUi.Toolbar(checkButton, stopButton, copyButton, dnsButton));

            // ---- the drop monitor
            var head = Ui.Text("Drop monitor", "Text", true, 14);
            var text = Ui.Para("Checks your router and the internet every second and DNS every 30 seconds, and records every drop with where it happened: this PC or its Wi-Fi, the router, or the modem and internet provider. Sleep is not counted. It runs in the background without a window or administrator rights, also while Tweak Bench is closed, and starts when you sign in. Its log stays on this PC.", "Muted", 12);
            monitorBox = Ui.Style(new CheckBox { Content = "Monitor for drops in the background", HorizontalAlignment = HorizontalAlignment.Left }, "Switch");
            monitorBox.IsChecked = Ctx.Settings.NetworkMonitor;
            monitorBox.Click += (s, e) => OnToggle();
            pillHost = new Border { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
            monitorText = Ui.Text("", "Muted", false, 12, true);
            monitorText.VerticalAlignment = VerticalAlignment.Center;
            var statusRow = new DockPanel { LastChildFill = true, Margin = new Thickness(0, 2, 0, 0) };
            statusRow.Children.Add(pillHost);
            statusRow.Children.Add(monitorText);
            rangeBox = new ComboBox { Width = 130, ToolTip = "Which drops to show" };
            rangeBox.Items.Add("Last 24 hours"); rangeBox.Items.Add("Last 7 days"); rangeBox.Items.Add("Last 30 days");
            rangeBox.SelectedIndex = 1;
            reportButton = Ui.IconButton("", "Show drop report", ShowMonitorReport, "Ghost", "What the monitor recorded, with likely causes and what to do");
            folderButton = Ui.IconButton("", "Open log folder", OpenFolder, "Ghost", "The monitor's log files (drops.jsonl, one minutes file per day)");
            markButton = Ui.IconButton("\uE70F", "Mark a change…", ToggleMarks, "Ghost", "Note something you changed (a new router, a setting, a cable) so the drop report compares before and after");
            freshButton = Ui.IconButton("\uE72C", "Start fresh…", OpenFresh, "Ghost", "After a change, count drops from now on so earlier ones stop distracting. Nothing is deleted, and earlier drops can be shown again.");
            var alerts = AlertSettings.Read();
            dropAlertBox = new CheckBox { Content = "Notify me when the connection drops (after 10 seconds) and when it is back", IsChecked = alerts.Drops, Margin = new Thickness(0, 2, 0, 0) };
            patternAlertBox = new CheckBox { Content = "Notify me about patterns: repeated drops, frequent blips, a drop right after heavy activity", IsChecked = alerts.Patterns };
            dropAlertBox.Click += (s, e) => SaveAlerts();
            patternAlertBox.Click += (s, e) => SaveAlerts();
            var testAlert = Ui.Button("Send a test notification", TestAlert, "Link", "Shows a notification the way the monitor would");
            var card = Ui.Card(Ui.Stack(6, head, text, monitorBox, statusRow, dropAlertBox, patternAlertBox, testAlert, Ui.Row(12, rangeBox, reportButton, freshButton, markButton, folderButton), freshLine, markPanel));
            card.Margin = new Thickness(0, 0, 0, 14);
            root.Children.Add(card);

            // ---- stress tests
            var stressHead = Ui.Text("Stress tests", "Text", true, 14);
            var stressText = Ui.Para("Bufferbloat test: downloads and then uploads as fast as possible for 10 seconds each (Cloudflare's speed test, a few hundred MB) and measures how much slower the connection answers while it is full. Calls and games lag when this grows. Connection burst: opens hundreds of connections within 5 seconds, like a browser restoring many tabs, and watches whether the router and the internet keep up. Both take about 30 seconds. The drop monitor may log blips meanwhile.", "Muted", 12);
            bloatButton = Ui.IconButton("\uE9D9", "Bufferbloat test", StartBloat, "Ghost", "How much the connection slows down when it is full");
            burstBox = new ComboBox { Width = 150, ToolTip = "How many connections to open at once (a browser opening 200 tabs can make 1,000 or more)" };
            foreach (int n in BurstTest.Sizes) burstBox.Items.Add(n.ToString("N0", CultureInfo.CurrentCulture) + " connections");
            burstBox.SelectedIndex = 1;
            burstButton = Ui.IconButton("\uE945", "Connection burst test", StartBurst, "Ghost", "Open many connections at once and see whether the router keeps up");
            var stressCard = Ui.Card(Ui.Stack(6, stressHead, stressText, Ui.Row(12, bloatButton, burstBox, burstButton)));
            stressCard.Margin = new Thickness(0, 0, 0, 14);
            root.Children.Add(stressCard);

            bar = new ProgressBar { Height = 4, Minimum = 0, Maximum = 100, Visibility = Visibility.Collapsed, Margin = new Thickness(0, 0, 0, 6) };
            progressText = Ui.Text("", "Muted", false, 12);
            progressText.Margin = new Thickness(0, 0, 0, 10);
            root.Children.Add(bar);
            root.Children.Add(progressText);
            root.Children.Add(tabHost);
            root.Children.Add(results);

            timer.Tick += (s, e) => { if (root.IsVisible) RefreshMonitor(); };
            if (!Ctx.IsDemo) timer.Start();
            UpdateButtons();
            ShowMonitorState(Ctx.IsDemo ? DemoStatus() : null, Ctx.IsDemo);
            ShowFreshLine();
            Select(current);
            return root;
        }

        public override void Shown() { if (!Ctx.IsDemo) RefreshMonitor(); }

        void UpdateButtons()
        {
            checkButton.IsEnabled = !running && !Ctx.IsDemo;
            bloatButton.IsEnabled = burstButton.IsEnabled = burstBox.IsEnabled = !running && !Ctx.IsDemo;
            monitorBox.IsEnabled = !syncing && !Ctx.IsDemo;
            reportButton.IsEnabled = !running;
            markButton.IsEnabled = !Ctx.IsDemo;
            dropAlertBox.IsEnabled = patternAlertBox.IsEnabled = !Ctx.IsDemo;
            rangeBox.IsEnabled = !running;
            stopButton.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
            copyButton.IsEnabled = report != null && !running;
            bar.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
        }

        // ------------------------------------------------------------------ the check

        void StartCheck()
        {
            RunTest("network check", "Checking the network", (progress, ct) => NetworkCheck.Run(7, progress, ct));
        }

        void StartBloat()
        {
            RunTest("bufferbloat test", "Testing latency under load", (progress, ct) =>
            {
                DateTime started = DateTime.Now;
                var clock = System.Diagnostics.Stopwatch.StartNew();
                var r = BloatTest.Run(progress, ct);
                return BloatTest.Report(r, started, clock.Elapsed);
            });
        }

        void StartBurst()
        {
            int n = BurstTest.Sizes[Math.Max(0, burstBox.SelectedIndex)];
            RunTest("connection burst test", "Opening " + n + " connections", (progress, ct) =>
            {
                DateTime started = DateTime.Now;
                var clock = System.Diagnostics.Stopwatch.StartNew();
                var r = BurstTest.Run(n, progress, ct);
                return BurstTest.Report(r, started, clock.Elapsed);
            });
        }

        /// <summary>Runs a check or test in the background with progress, then shows its report.</summary>
        void RunTest(string title, string busy, Func<Action<string, int>, CancellationToken, DiagReport> work)
        {
            if (running) return;
            running = true;
            cts = new CancellationTokenSource();
            var ct = cts.Token;
            bar.Value = 0;
            progressText.Text = "Starting…";
            UpdateButtons();
            Action<string, int> progress = (s, p) => Ctx.OnUi(() =>
            {
                if (!running) return;
                progressText.Text = s;
                if (p >= 0) bar.Value = p;
            });
            DiagReport result = null;
            Ctx.RunInBackground(busy, () => { result = work(progress, ct); }, () =>
            {
                running = false;
                Put(new ShownResult { Key = title, Label = char.ToUpper(title[0]) + title.Substring(1), Title = title, Report = result,
                    Progress = (result.Cancelled ? "Stopped early. " : "") + "Finished " + result.Started.ToString("t") + ", took " + EventAnalyzer.Duration(result.Took) + "." });
            }, ex =>
            {
                running = false;
                progressText.Text = "";
                UpdateButtons();
                Ctx.SetStatus("The " + title + " failed: " + ex.Message, true);
            });
        }

        void Stop() { if (cts != null) cts.Cancel(); progressText.Text = "Stopping…"; }

        void Copy()
        {
            if (report == null) return;
            Ui.CopyText(report.Text("Tweak Bench " + Release.Version + " " + reportTitle));
            Ctx.SetStatus("The report was copied.", false);
        }

        /// <summary>Shows a finished report (also used by the screenshot renderer with a sample report).</summary>
        public void Show(DiagReport r, string key = "network check")
        {
            Put(new ShownResult { Key = key, Label = char.ToUpper(key[0]) + key.Substring(1), Title = key, Report = r, Progress = "" });
        }

        /// <summary>Keeps a result (replacing the previous one of its kind) and shows it.</summary>
        void Put(ShownResult s)
        {
            shown.RemoveAll(x => x.Key == s.Key);
            shown.Add(s);
            Select(s);
        }

        void Select(ShownResult s)
        {
            current = s;
            report = s == null ? null : s.Report;
            reportTitle = s == null ? "network check" : s.Title;
            if (copyButton == null) return;   // not built yet: Build renders it
            progressText.Text = s == null ? "" : s.Progress ?? "";
            chartHost.Children.Clear();
            if (s != null && s.Charts != null) s.Charts();
            ShowTabs();
            UpdateButtons();
            Render();
        }

        /// <summary>Hides the result on screen. It is kept: its button above brings it back.</summary>
        void HideCurrent()
        {
            if (current == null) return;
            Select(null);
        }

        /// <summary>One button per kept result, to switch between them, and one to hide the one on screen.</summary>
        void ShowTabs()
        {
            tabHost.Children.Clear();
            SetLabel(reportButton, current != null && current.Key == "drop report" ? "Hide drop report" : "Show drop report");
            if (shown.Count == 0) return;
            var row = new WrapPanel { Margin = new Thickness(0, 0, 0, 10) };
            if (shown.Count > 1 || current == null)
            {
                var label = Ui.Text(current == null ? "Hidden results:" : "Results:", "Muted", false, 12);
                label.VerticalAlignment = VerticalAlignment.Center;
                label.Margin = new Thickness(0, 0, 8, 0);
                row.Children.Add(label);
                foreach (var s in shown)
                {
                    var item = s;
                    var b = Ui.Button(current == null ? "Show " + Short(s) : s.Label, () => Select(item), s == current ? "Primary" : "Ghost", s == current ? "Shown below" : "Show the " + s.Title + " again");
                    b.Margin = new Thickness(0, 0, 6, 4);
                    row.Children.Add(b);
                }
            }
            if (current != null)
            {
                var hide = Ui.IconButton("\uE711", shown.Count > 1 ? "Hide" : "Hide " + Short(current), HideCurrent, "Ghost", "Hide it. It stays a click away here until the next one replaces it.");
                hide.Margin = new Thickness(0, 0, 0, 4);
                row.Children.Add(hide);
            }
            tabHost.Children.Add(row);
        }

        static string Short(ShownResult s) { return s.Title.Split('(')[0].Trim(); }

        static void SetLabel(Button b, string text)
        {
            var panel = b == null ? null : b.Content as StackPanel;
            var t = panel == null ? null : panel.Children.OfType<TextBlock>().LastOrDefault();
            if (t != null) t.Text = text;
        }

        void Render()
        {
            results.Children.Clear();
            chartHost.Margin = new Thickness(0, 10, 0, 0);
            if (report == null)
            {
                if (shown.Count > 0) return;   // hidden: the buttons above bring it back
                results.Children.Add(Ui.Note(Ctx.IsDemo ? "The network check does not run in the demo." : "No check has run yet. For the most useful result, run it while the problem is happening, or turn on the drop monitor and look at its report later.", "Info"));
                return;
            }
            DiagnosticsPage.RenderChecks(results, report);
            var fixes = Guides(report, current != null && current.Key == "network check");
            if (fixes != null) results.Children.Insert(Math.Min(1, results.Children.Count), fixes);
            // The drop report's charts go right under its headline, like the fixes do for a check.
            if (chartHost.Children.Count > 0) results.Children.Insert(Math.Min(1, results.Children.Count), chartHost);
        }

        // ------------------------------------------------------------------ guided fixes

        /// <summary>The "Suggested fixes" section: one card per guide, the first one open.</summary>
        FrameworkElement Guides(DiagReport r, bool isCheck)
        {
            if (r.Guides.Count == 0)
            {
                if (!isCheck || r.Cancelled || r.Checks.Any(c => c.Status == CheckStatus.Problem)) return null;
                var none = Ui.Note("No changes suggested: Tweak Bench found nothing common and fixable in your setup.", "Good");
                none.Margin = new Thickness(0, 10, 0, 0);
                return none;
            }
            var panel = new StackPanel();
            var section = Ui.Section("Suggested fixes", "Common changes that should help, with the steps for the equipment Tweak Bench recognised. Tweak Bench does not change these for you; menu names can differ a little between models and firmware versions.");
            section.Margin = new Thickness(0, 14, 0, 4);
            panel.Children.Add(section);
            bool first = true;
            foreach (var g in r.Guides)
            {
                var head = new DockPanel { LastChildFill = true };
                string k = g.Impact == CheckStatus.Problem ? "Bad" : g.Impact == CheckStatus.Warning ? "Warn" : "Info";
                var pill = Ui.Pill(g.Impact == CheckStatus.Problem ? "Do this first" : g.Impact == CheckStatus.Warning ? "Worth doing" : "Nice to have", k, k + "Bg");
                pill.Margin = new Thickness(0, 0, 10, 0);
                pill.VerticalAlignment = VerticalAlignment.Center;
                head.Children.Add(pill);
                head.Children.Add(Ui.Text(g.Title + (g.Variant.Length > 0 ? "  ·  " + g.Variant : ""), "Text", true, 13, true));

                var body = new StackPanel { Margin = new Thickness(0, 8, 0, 2) };
                if (g.Why.Length > 0) body.Children.Add(Ui.Para(g.Why, "Muted", 12));
                for (int i = 0; i < g.Steps.Count; i++)
                {
                    var grid = new Grid { Margin = new Thickness(0, 6, 0, 0) };
                    grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) });
                    grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    var n = Ui.Text((i + 1) + ".", "Muted", true, 12);
                    var t = Ui.Para(g.Steps[i], "Text", 12);
                    Grid.SetColumn(t, 1);
                    grid.Children.Add(n);
                    grid.Children.Add(t);
                    body.Children.Add(grid);
                }
                if (g.Links.Count > 0)
                {
                    var links = new WrapPanel { Margin = new Thickness(24, 8, 0, 0) };
                    foreach (var l in g.Links)
                    {
                        var target = l.Value;
                        var b = Ui.Button(l.Key, () => OpenLink(target), "Ghost", target.StartsWith("http", StringComparison.OrdinalIgnoreCase) ? target : null);
                        b.Margin = new Thickness(0, 0, 8, 0);
                        links.Children.Add(b);
                    }
                    body.Children.Add(links);
                }
                if (g.After.Length > 0) { var a = Ui.Para("Afterwards: " + g.After, "Muted", 12); a.Margin = new Thickness(0, 8, 0, 0); body.Children.Add(a); }

                var ex = new Expander { Header = head, Content = body, IsExpanded = first };
                first = false;
                var card = Ui.Card(ex);
                card.Margin = new Thickness(0, 4, 0, 4);
                panel.Children.Add(card);
            }
            return panel;
        }

        /// <summary>Opens a guide's shortcut. Only opens things; nothing is changed.</summary>
        void OpenLink(string target)
        {
            try
            {
                if (target == "copy") { Copy(); return; }
                if (target.StartsWith("page:", StringComparison.Ordinal)) { Ctx.Navigate(target.Substring(5)); return; }
                if (target == "devmgmt") { Process.Start(new ProcessStartInfo("devmgmt.msc") { UseShellExecute = true })?.Dispose(); return; }
                if (target.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || target.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                    Process.Start(new ProcessStartInfo(target) { UseShellExecute = true })?.Dispose();
            }
            catch (Exception ex) { Ctx.SetStatus("Could not open it: " + ex.Message, true); }
        }

        // ------------------------------------------------------------------ the monitor

        void OnToggle()
        {
            bool want = monitorBox.IsChecked == true;
            Ctx.Settings.NetworkMonitor = want;
            Ctx.SaveSettings();
            syncing = true;
            UpdateButtons();
            monitorText.Text = want ? "Starting the monitor…" : "Stopping the monitor…";
            string exe = AppExePath;
            Task.Run(() =>
            {
                string error;
                bool ok = NetMonitorControl.Sync(want, exe, Release.Version, out error);
                Ctx.OnUi(() =>
                {
                    syncing = false;
                    UpdateButtons();
                    if (!ok && error.Length > 0) Ctx.SetStatus("Network monitor: " + error, true);
                    else Ctx.SetStatus(want ? "The network monitor is running. It also starts when you sign in." : "The network monitor was stopped and removed from sign-in.", false);
                    RefreshMonitor();
                });
            });
        }

        void RefreshMonitor()
        {
            if (refreshing || syncing) return;
            refreshing = true;
            Task.Run(() =>
            {
                bool on = NetMonitorControl.IsRunning();
                var st = on ? NetMonitorStatus.Read() : null;
                Ctx.OnUi(() => { refreshing = false; ShowMonitorState(st, on); });
            });
        }

        void ShowMonitorState(NetMonitorStatus st, bool on)
        {
            if (!on)
            {
                pillHost.Child = ToolsUi.StatusPill("Off", "muted");
                monitorText.Text = Ctx.Settings.NetworkMonitor ? "Turned on, but not running. It starts again when you sign in, or switch it off and on." : "Not monitoring.";
                return;
            }
            if (st == null || (DateTime.Now - st.Updated).TotalSeconds > 30)
            {
                pillHost.Child = ToolsUi.StatusPill("Running", "info");
                monitorText.Text = "Monitoring. Waiting for the first results…";
                return;
            }
            string kind = st.State == "online" ? "good" : st.State == "slow" || st.State == "dns" ? "warn" : st.State == "starting" ? "info" : "bad";
            pillHost.Child = ToolsUi.StatusPill(st.State == "online" ? "Online" : st.State == "slow" ? "Slow" : st.State == "dns" ? "DNS failing" : st.State == "starting" ? "Starting" : "Down", kind);
            string since = st.CountFromText.Length > 0 ? " since you started fresh" : " today";
            monitorText.Text = st.Line() + " · " + (st.DropsToday == 0 ? "no drops" : st.DropsToday == 1 ? "1 drop" : st.DropsToday + " drops") + since;
        }

        static NetMonitorStatus DemoStatus()
        {
            return new NetMonitorStatus { State = "online", Kind = "Wi-Fi", Ssid = "Home", Signal = -71, RouterMs = 3, InternetMs = 19, DropsToday = 1, UpdatedText = NetMonitorLog.Stamp(DateTime.Now) };
        }

        void ShowMonitorReport()
        {
            if (current != null && current.Key == "drop report") { HideCurrent(); return; }
            LoadMonitorReport();
        }

        /// <summary>Reads the logs and shows the drop report, counting from the latest fresh start unless earlier drops are shown.</summary>
        void LoadMonitorReport()
        {
            int days = ReportDays[Math.Max(0, rangeBox.SelectedIndex)];
            DateTime now = DateTime.Now, from = now.AddDays(-days);
            if (Ctx.IsDemo)
            {
                var demoDrops = NetMonitorReport.SampleDrops(now);
                var demoMinutes = DemoMinutes(now);
                ShowReport(DemoReport(demoDrops, demoMinutes, from, now), demoDrops, demoMinutes, from, now, DemoMarks(now));
                return;
            }
            DiagReport result = null;
            List<NetDrop> drops = null;
            List<NetMinute> minutes = null;
            List<NetMark> marks = null;
            DateTime start = from;
            bool earlier = showEarlier;
            Task.Run(() =>
            {
                try
                {
                    marks = NetMarks.Read();
                    result = NetFresh.Report(NetMonitorLog.ReadDrops(from), NetMonitorLog.ReadMinutes(from), marks, NetCompare.FromLogs(now), from, now, earlier, out drops, out minutes, out start);
                }
                catch (Exception ex) { Ctx.SetStatus("The drop report could not be read: " + ex.Message, true); return; }
                Ctx.OnUi(() =>
                {
                    string range = rangeBox.Text.ToLowerInvariant();
                    string fresh = start > from ? ", since you started fresh " + NetFresh.When(start) : "";
                    Put(new ShownResult { Key = "drop report", Label = "Drop report", Title = "drop report (" + range + fresh + ")", Report = result, Progress = "Drop report for the " + range + fresh + ".",
                        Charts = () => ShowCharts(drops, minutes, start, now, marks) });
                });
            });
        }

        /// <summary>Shows a drop report with its activity charts (also used by the screenshot renderer with sample data).</summary>
        public void ShowReport(DiagReport r, List<NetDrop> drops, List<NetMinute> minutes, DateTime from, DateTime to, List<NetMark> marks = null)
        {
            Put(new ShownResult { Key = "drop report", Label = "Drop report", Title = "drop report", Report = r, Progress = "", Charts = () => ShowCharts(drops, minutes, from, to, marks) });
        }

        public static List<NetMinute> DemoMinutes(DateTime now)
        {
            var minutes = ChartData.MinutesFromSamples(NetActivity.SampleHistory(now.AddHours(-1), "Jancy", now));
            // Blips: frequent before the change marked half an hour ago, rare after it.
            var rnd = new Random(3);
            foreach (var m in minutes)
            {
                bool before = m.Time < now.AddMinutes(-30);
                m.Blips = rnd.Next(100) < (before ? 35 : 4) ? 1 + rnd.Next(before ? 3 : 1) : 0;
                m.BlipSeconds = m.Blips * 2;
                m.InternetOk = m.Samples - m.BlipSeconds;
            }
            return minutes;
        }

        public static List<NetMark> DemoMarks(DateTime now) { return new List<NetMark> { new NetMark { Time = now.AddMinutes(-30), Text = "Turned on IP passthrough" } }; }

        /// <summary>The demo's drop report, with a before-and-after comparison as it reads after a day.</summary>
        public static DiagReport DemoReport(List<NetDrop> drops, List<NetMinute> minutes, DateTime from, DateTime to)
        {
            var r = NetMonitorReport.Build(drops, minutes, from, to);
            var mark = DemoMarks(to)[0];
            NetCompare.AddTo(r, new List<DiagCheck>
            {
                NetCompare.Judge(mark,
                    new NetPeriod { MonitoredSeconds = 26 * 3600, Drops = 40, DownSeconds = 540, Blips = 310, TypicalMs = 24 },
                    new NetPeriod { MonitoredSeconds = 22 * 3600, Drops = 1, DownSeconds = 6, Blips = 14, TypicalMs = 21 }),
            });
            return r;
        }

        void ShowCharts(List<NetDrop> drops, List<NetMinute> minutes, DateTime from, DateTime to, List<NetMark> marks)
        {
            chartHost.Children.Clear();
            marks = marks ?? new List<NetMark>();
            bool any = minutes.Count > 0;
            var withActivity = drops.Where(d => d.Kind == NetDrop.KindDrop && d.Activity != null && d.Activity.Timeline.Count > 0).OrderByDescending(d => d.Start).Take(5).ToList();
            if (!any && withActivity.Count == 0) return;

            var panel = new StackPanel();
            panel.Children.Add(Ui.Heading("Network activity", "H2"));
            var blurb = Ui.Para("What this PC sent and received, short blips, and which apps opened new connections, with drops marked in red and your marked changes as dashed lines. Hover for the numbers. Windows only tells apps without administrator rights how many connections each app has, not how much data each one moves, so speed is for the whole PC.", "Muted", 12);
            blurb.Margin = new Thickness(0, 3, 0, 10);
            panel.Children.Add(blurb);
            // One colour per app across the whole card: the busiest apps over the overview and every close-up.
            List<ChartBucket> overview = null;
            if (any)
            {
                DateTime first = minutes.Min(m => m.Time);
                if (first > from) from = first;      // start where monitoring began rather than with an empty stretch
                overview = ChartData.FromMinutes(minutes, from, to, 240);
            }
            var closeUps = withActivity.ToDictionary(d => d, d => ChartData.FromSamples(d.Activity.Timeline));
            var palette = ChartData.TopApps((overview ?? new List<ChartBucket>()).Concat(closeUps.Values.SelectMany(b => b)).ToList(), 5);
            if (overview != null) panel.Children.Add(new ActivityChart(overview, drops, false, palette, marks, true).Root);
            if (withActivity.Count > 0)
            {
                var head = Ui.Text("Just before each drop", "Text", true, 13);
                head.Margin = new Thickness(0, 14, 0, 4);
                panel.Children.Add(head);
                bool open = true;
                foreach (var d in withActivity)
                {
                    string busy = NetActivity.Describe(d.Activity);
                    var ex = new Expander
                    {
                        Header = Ui.Text(d.Start.ToString("ddd d MMM ", CultureInfo.CurrentCulture) + d.Start.ToString("T", CultureInfo.CurrentCulture) + ", down for " + EventAnalyzer.Duration(TimeSpan.FromSeconds(Math.Max(1, Math.Round(d.Seconds))))
                            + (busy.Length > 0 ? " - " + busy : " - no unusual activity before it"), d.Activity.Spike ? "Text" : "Muted", d.Activity.Spike, 12, true),
                        IsExpanded = open && d.Activity.Spike,
                        Margin = new Thickness(0, 4, 0, 4),
                        Content = new ActivityChart(closeUps[d], new List<NetDrop> { d }, true, palette).Root,
                    };
                    if (d.Activity.Spike) open = false;
                    panel.Children.Add(ex);
                }
            }
            var card = Ui.Card(panel);
            card.Margin = new Thickness(0, 0, 0, 14);
            chartHost.Children.Add(card);
        }

        // ------------------------------------------------------------------ notifications

        void SaveAlerts()
        {
            var a = AlertSettings.Read();
            a.Drops = dropAlertBox.IsChecked == true;
            a.Patterns = patternAlertBox.IsChecked == true;
            try { a.Save(); }
            catch (Exception ex) { Ctx.SetStatus("The notification setting could not be saved: " + ex.Message, true); return; }
            bool on = NetMonitorControl.IsRunning();
            Ctx.SetStatus((a.Drops || a.Patterns ? "Notifications on." : "Notifications off.") + (on || !(a.Drops || a.Patterns) ? " The monitor picks this up within 30 seconds." : " They come from the drop monitor, so turn it on too."), false);
        }

        void TestAlert()
        {
            if (testNotifier == null) testNotifier = new TrayNotifier();
            if (!testNotifier.Show("Back online", "The connection was down for 28 seconds: modem or internet provider. (This is a test.)", false))
            {
                Ctx.SetStatus("Windows did not show it: " + testNotifier.LastError + ". Check Settings > System > Notifications.", true);
                return;
            }
            Ctx.SetStatus("Sent. If nothing appeared, check that notifications are on for Tweak Bench in Settings > System > Notifications, and that Do not disturb is off.", false);
            var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(TrayNotifier.ShowSeconds + 1) };
            t.Tick += (s, e) => { t.Stop(); if (testNotifier != null) { testNotifier.Dispose(); testNotifier = null; } };
            t.Start();
        }

        // ------------------------------------------------------------------ marked changes

        void ToggleMarks()
        {
            if (markPanel.Visibility == Visibility.Visible) { markPanel.Visibility = Visibility.Collapsed; return; }
            markPanel.Visibility = Visibility.Visible;
            if (freshBox != null) freshBox.IsChecked = false;
            BuildMarks();
        }

        void BuildMarks()
        {
            markPanel.Children.Clear();
            var intro = Ui.Para("Changed something, like a new router, a router setting, a cable or a driver? Note it here, and the drop report compares drops and blips before and after it. Set the time to when you made the change.", "Muted", 12);
            intro.Margin = new Thickness(0, 4, 0, 6);
            markPanel.Children.Add(intro);
            bool wasFresh = freshBox != null && freshBox.IsChecked == true;
            freshBox = new CheckBox { Content = "Start fresh from this time: the drop report and drop counts leave out what happened before it (nothing is deleted; what changed is optional)", IsChecked = wasFresh, Margin = new Thickness(0, 0, 0, 6) };
            Border whatFrame, whenFrame;
            var what = Input("", 280, out whatFrame);
            what.ToolTip = "What changed, for example \"Turned on IP passthrough\"";
            var when = Input(DateTime.Now.ToString("g", CultureInfo.CurrentCulture), 170, out whenFrame);
            when.ToolTip = "When you made the change (date and time)";
            Action save = () =>
            {
                DateTime at;
                bool fresh = freshBox.IsChecked == true;
                if (what.Text.Trim().Length == 0 && !fresh) { Ctx.SetStatus("Type what changed first.", true); return; }
                if (!DateTime.TryParse(when.Text, CultureInfo.CurrentCulture, DateTimeStyles.AssumeLocal, out at)) { Ctx.SetStatus("The time could not be read. Use the same form as the one shown.", true); return; }
                if (at > DateTime.Now.AddMinutes(1)) { Ctx.SetStatus("The time is in the future.", true); return; }
                try { NetMarks.Add(at, what.Text, fresh); }
                catch (Exception ex) { Ctx.SetStatus("The change could not be saved: " + ex.Message, true); return; }
                if (fresh)
                {
                    showEarlier = false;
                    freshBox.IsChecked = false;
                    Ctx.SetStatus("Started fresh. The drop report and drop counts now start " + NetFresh.When(at) + ", and the report compares before and after it. The monitor's count catches up within 30 seconds.", false);
                }
                else Ctx.SetStatus("Marked. The drop report now compares before and after it.", false);
                AfterMarksChanged();
            };
            what.KeyDown += (s, e) => { if (e.Key == System.Windows.Input.Key.Enter) save(); };
            var saveButton = Ui.Button("Save", save, "Primary");
            saveButton.VerticalAlignment = VerticalAlignment.Bottom;
            markPanel.Children.Add(freshBox);
            markPanel.Children.Add(Ui.Row(8, Labelled("What changed", whatFrame), Labelled("When", whenFrame), saveButton));
            if (wasFresh) what.Focus();

            var marks = NetMarks.Read();
            if (marks.Count > 0)
            {
                var cap = Ui.Text("Marked changes", "Text", true, 12);
                cap.Margin = new Thickness(0, 10, 0, 2);
                markPanel.Children.Add(cap);
                foreach (var m in marks.OrderByDescending(x => x.Time).Take(10))
                {
                    var mark = m;
                    var line = Ui.Text(m.Time.ToString("g", CultureInfo.CurrentCulture) + "  " + m.Text + (m.Fresh ? "  (fresh start)" : ""), "Text", false, 12);
                    line.VerticalAlignment = VerticalAlignment.Center;
                    var remove = Ui.Button("Remove", () =>
                    {
                        try { NetMarks.Remove(mark); } catch (Exception ex) { Ctx.SetStatus("Could not remove it: " + ex.Message, true); return; }
                        AfterMarksChanged();
                    }, "Link", mark.Fresh ? "Remove this fresh start: the drop report counts from the one before, or from the start of the range (the monitor's records stay)" : "Remove this mark (the monitor's records stay)");
                    markPanel.Children.Add(Ui.Row(10, line, remove));
                }
            }
        }

        /// <summary>Start fresh…: opens the mark form with "Start fresh" ticked and the time set to now.</summary>
        void OpenFresh()
        {
            if (freshBox == null) freshBox = new CheckBox();
            freshBox.IsChecked = true;
            markPanel.Visibility = Visibility.Visible;
            BuildMarks();
        }

        void AfterMarksChanged()
        {
            BuildMarks();
            ShowFreshLine();
            if (current != null && current.Key == "drop report") LoadMonitorReport();
        }

        /// <summary>Under the buttons while a fresh start is in effect: since when the report counts, and a switch to show earlier drops again.</summary>
        void ShowFreshLine()
        {
            freshLine.Children.Clear();
            NetMark fresh = null;
            if (!Ctx.IsDemo) { try { fresh = NetFresh.Latest(NetMarks.Read(), DateTime.Now); } catch (Exception) { } }
            if (fresh == null) { freshLine.Visibility = Visibility.Collapsed; showEarlier = false; return; }
            freshLine.Visibility = Visibility.Visible;
            var text = Ui.Text((showEarlier ? "Showing earlier drops too. You started fresh " : "Counting drops from your fresh start ") + NetFresh.When(fresh.Time)
                + (fresh.Text == NetFresh.DefaultText ? "" : " (\"" + fresh.Text + "\")") + ".", "Muted", false, 12, true);
            text.VerticalAlignment = VerticalAlignment.Center;
            var toggle = Ui.Button(showEarlier ? "Hide earlier drops" : "Show earlier drops", () =>
            {
                showEarlier = !showEarlier;
                ShowFreshLine();
                LoadMonitorReport();
            }, "Link", showEarlier ? "Count only from the fresh start again" : "Include the drops from before the fresh start in the drop report (until you hide them again)");
            freshLine.Children.Add(text);
            freshLine.Children.Add(toggle);
            toggle.Margin = new Thickness(10, 0, 0, 0);
        }

        static FrameworkElement Labelled(string label, FrameworkElement control)
        {
            var t = Ui.Text(label, "Muted", false, 11);
            t.Margin = new Thickness(2, 0, 0, 2);
            var p = new StackPanel();
            p.Children.Add(t);
            p.Children.Add(control);
            return p;
        }

        static TextBox Input(string text, double width, out Border frame)
        {
            var box = new TextBox { Text = text, Width = width, Height = 30, BorderThickness = new Thickness(0), Background = System.Windows.Media.Brushes.Transparent, Padding = new Thickness(8, 0, 8, 0), VerticalContentAlignment = VerticalAlignment.Center };
            box.SetResourceReference(Control.ForegroundProperty, "Text");
            box.SetResourceReference(TextBoxBase.CaretBrushProperty, "Text");
            frame = new Border { Child = box, CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1) };
            Ui.Ref(frame, Border.BackgroundProperty, "Input");
            Ui.Ref(frame, Border.BorderBrushProperty, "Border");
            return box;
        }

        void OpenFolder()
        {
            try
            {
                Directory.CreateDirectory(NetMonitorLog.Folder);
                Process.Start(new ProcessStartInfo(NetMonitorLog.Folder) { UseShellExecute = true })?.Dispose();
            }
            catch (Exception ex) { Ctx.SetStatus("The folder could not be opened: " + ex.Message, true); }
        }
    }
}
