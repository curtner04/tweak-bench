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

        Button checkButton, stopButton, copyButton, reportButton, folderButton, dnsButton;
        CheckBox monitorBox;
        ComboBox rangeBox;
        Border pillHost;
        TextBlock monitorText;
        ProgressBar bar;
        TextBlock progressText;
        readonly StackPanel results = new StackPanel();
        readonly StackPanel chartHost = new StackPanel();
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
            var card = Ui.Card(Ui.Stack(6, head, text, monitorBox, statusRow, Ui.Row(12, rangeBox, reportButton, folderButton)));
            card.Margin = new Thickness(0, 0, 0, 14);
            root.Children.Add(card);

            bar = new ProgressBar { Height = 4, Minimum = 0, Maximum = 100, Visibility = Visibility.Collapsed, Margin = new Thickness(0, 0, 0, 6) };
            progressText = Ui.Text("", "Muted", false, 12);
            progressText.Margin = new Thickness(0, 0, 0, 10);
            root.Children.Add(bar);
            root.Children.Add(progressText);
            root.Children.Add(chartHost);
            root.Children.Add(results);

            timer.Tick += (s, e) => { if (root.IsVisible) RefreshMonitor(); };
            if (!Ctx.IsDemo) timer.Start();
            UpdateButtons();
            ShowMonitorState(Ctx.IsDemo ? DemoStatus() : null, Ctx.IsDemo);
            Render();
            return root;
        }

        public override void Shown() { if (!Ctx.IsDemo) RefreshMonitor(); }

        void UpdateButtons()
        {
            checkButton.IsEnabled = !running && !Ctx.IsDemo;
            monitorBox.IsEnabled = !syncing && !Ctx.IsDemo;
            reportButton.IsEnabled = !running;
            rangeBox.IsEnabled = !running;
            stopButton.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
            copyButton.IsEnabled = report != null && !running;
            bar.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
        }

        // ------------------------------------------------------------------ the check

        void StartCheck()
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
            Ctx.RunInBackground("Checking the network", () => { result = NetworkCheck.Run(7, progress, ct); }, () =>
            {
                running = false;
                chartHost.Children.Clear();
                report = result;
                reportTitle = "network check";
                progressText.Text = (result.Cancelled ? "Stopped early. " : "") + "Finished " + result.Started.ToString("t") + ", took " + EventAnalyzer.Duration(result.Took) + ".";
                UpdateButtons();
                Render();
            }, ex =>
            {
                running = false;
                progressText.Text = "";
                UpdateButtons();
                Ctx.SetStatus("The network check failed: " + ex.Message, true);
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
        public void Show(DiagReport r) { report = r; if (copyButton != null) { UpdateButtons(); Render(); } }

        void Render()
        {
            results.Children.Clear();
            if (report == null)
            {
                results.Children.Add(Ui.Note(Ctx.IsDemo ? "The network check does not run in the demo." : "No check has run yet. For the most useful result, run it while the problem is happening, or turn on the drop monitor and look at its report later.", "Info"));
                return;
            }
            DiagnosticsPage.RenderChecks(results, report);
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
            monitorText.Text = st.Line() + " · " + (st.DropsToday == 0 ? "no drops today" : st.DropsToday == 1 ? "1 drop today" : st.DropsToday + " drops today");
        }

        static NetMonitorStatus DemoStatus()
        {
            return new NetMonitorStatus { State = "online", Kind = "Wi-Fi", Ssid = "Home", Signal = -71, RouterMs = 3, InternetMs = 19, DropsToday = 1, UpdatedText = NetMonitorLog.Stamp(DateTime.Now) };
        }

        void ShowMonitorReport()
        {
            int days = ReportDays[Math.Max(0, rangeBox.SelectedIndex)];
            DateTime now = DateTime.Now, from = now.AddDays(-days);
            if (Ctx.IsDemo)
            {
                var demoDrops = NetMonitorReport.SampleDrops(now);
                ShowReport(NetMonitorReport.Build(demoDrops, new List<NetMinute>(), from, now), demoDrops, DemoMinutes(now), from, now);
                return;
            }
            DiagReport result = null;
            List<NetDrop> drops = null;
            List<NetMinute> minutes = null;
            Task.Run(() =>
            {
                try
                {
                    drops = NetMonitorLog.ReadDrops(from);
                    minutes = NetMonitorLog.ReadMinutes(from);
                    result = NetMonitorReport.Build(drops, minutes, from, now);
                }
                catch (Exception ex) { Ctx.SetStatus("The drop report could not be read: " + ex.Message, true); return; }
                Ctx.OnUi(() =>
                {
                    ShowCharts(drops, minutes, from, now);
                    report = result;
                    reportTitle = "drop report (" + rangeBox.Text.ToLowerInvariant() + ")";
                    progressText.Text = "Drop report for the " + rangeBox.Text.ToLowerInvariant() + ".";
                    UpdateButtons();
                    Render();
                });
            });
        }

        /// <summary>Shows a drop report with its activity charts (also used by the screenshot renderer with sample data).</summary>
        public void ShowReport(DiagReport r, List<NetDrop> drops, List<NetMinute> minutes, DateTime from, DateTime to)
        {
            ShowCharts(drops, minutes, from, to);
            report = r;
            reportTitle = "drop report";
            if (copyButton != null) { UpdateButtons(); Render(); }
        }

        static List<NetMinute> DemoMinutes(DateTime now)
        {
            return ChartData.MinutesFromSamples(NetActivity.SampleHistory(now.AddHours(-1), "Jancy", now));
        }

        void ShowCharts(List<NetDrop> drops, List<NetMinute> minutes, DateTime from, DateTime to)
        {
            chartHost.Children.Clear();
            bool any = minutes.Any(m => m.RxBytes > 0 || m.NewConns > 0);
            var withActivity = drops.Where(d => d.Kind == NetDrop.KindDrop && d.Activity != null && d.Activity.Timeline.Count > 0).OrderByDescending(d => d.Start).Take(5).ToList();
            if (!any && withActivity.Count == 0) return;

            var panel = new StackPanel();
            panel.Children.Add(Ui.Heading("Network activity", "H2"));
            var blurb = Ui.Para("What this PC sent and received, and which apps opened new connections, with drops marked in red. Hover for the numbers. Windows only tells apps without administrator rights how many connections each app has, not how much data each one moves, so speed is for the whole PC.", "Muted", 12);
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
            if (overview != null) panel.Children.Add(new ActivityChart(overview, drops, false, palette).Root);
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
