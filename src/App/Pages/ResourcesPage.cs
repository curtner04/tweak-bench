using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using TweakBench.Core;
using TweakBench.Tools;

namespace TweakBench.App
{
    /// <summary>
    /// What's using my PC: "Right now" lists apps (their processes added up) by processor, graphics, memory and network use, with an End button;
    /// "Timeline" shows what the background recorder ("Tweak Bench.exe --resource-recorder") saw, so a UPS alarm or a slow moment can be
    /// looked up afterwards. Read-only apart from End, the recorder's own files and its sign-in entry.
    /// </summary>
    public sealed class ResourcesPage : PageBase
    {
        static readonly string[] RangeNames = { "Last 15 minutes", "Last hour", "Last 6 hours", "Last 24 hours", "Last 7 days" };
        static readonly TimeSpan[] RangeLengths = { TimeSpan.FromMinutes(15), TimeSpan.FromHours(1), TimeSpan.FromHours(6), TimeSpan.FromHours(24), TimeSpan.FromDays(7) };
        static readonly string[] ColumnNames = { "App", "Processor", "Graphics", "Memory", "Video memory", "Network" };
        const int MaxBuckets = 240;

        bool timelineTab;
        RadioButton tabNow, tabTimeline;
        readonly StackPanel nowHost = new StackPanel(), timelineHost = new StackPanel();
        readonly DispatcherTimer timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };

        // ---- right now
        ResourceSampler sampler;
        ResourceSample sample;
        bool sampling, paused;
        readonly StackPanel summary = new StackPanel(), findings = new StackPanel(), rows = new StackPanel();
        readonly ResourceSort liveSort = new ResourceSort(ResourceColumn.Processor);
        ComboBox sortBox;
        CheckBox allBox;
        Button pauseButton;
        readonly HashSet<string> expanded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // ---- timeline
        CheckBox recorderBox;
        ComboBox keepBox, rangeBox;
        TextBlock recorderText, rangeText;
        DatePicker datePicker;
        TextBox timeBox;
        bool syncing, loading;
        int rangeIndex = 1;
        /// <summary>End of the shown stretch; null follows "now".</summary>
        DateTime? windowEnd;
        TimeSpan windowLength = TimeSpan.FromHours(1);
        List<ResourceRecord> records = new List<ResourceRecord>();
        List<ResourceBucket> buckets = new List<ResourceBucket>();
        ResourceChart chart;
        readonly ResourceSort momentSort = new ResourceSort();
        readonly StackPanel chartHost = new StackPanel(), detailHost = new StackPanel(), peakHost = new StackPanel();
        DateTime loadedAt = DateTime.MinValue;

        public ResourcesPage(UiContext ctx) : base(ctx) { timer.Tick += (s, e) => Tick(); }

        public override string Id { get { return "resources"; } }
        public override string Title { get { return "What's using my PC"; } }
        public override string Subtitle { get { return "Which apps use the processor, graphics cards, memory and network now, and a timeline to look back at what ran when."; } }
        public override string Glyph { get { return ""; } }

        /// <summary>Called once when Tweak Bench opens: when the recorder is wanted, makes sure this version runs it. Quiet unless something fails.</summary>
        public static void EnsureOnStart(UiContext ctx)
        {
            if (ctx.IsDemo || !ctx.Settings.ResourceRecorder) return;
            Task.Run(() =>
            {
                string error;
                if (!ResourceRecorderControl.Sync(true, NotificationPanel.AppExePath, Release.Version, out error) && error.Length > 0) ctx.SetStatus("Resource recorder: " + error, true);
            });
        }

        protected override FrameworkElement Build()
        {
            var root = new StackPanel();
            root.Children.Add(ToolsUi.Intro("Right now shows which apps are using this PC, with each app's processes added up (a browser's tabs count for the browser). Timeline shows what the background recorder saw, so after a UPS alarm, a fan roar or a freeze you can look back and see which app did it. Nothing is changed unless you press End."));

            tabNow = new RadioButton { Content = "Right now", GroupName = "resourceTabs", IsChecked = true };
            tabTimeline = new RadioButton { Content = "Timeline", GroupName = "resourceTabs" };
            Ui.Style(tabNow, "TabBtn"); Ui.Style(tabTimeline, "TabBtn");
            tabNow.Checked += (s, e) => { timelineTab = false; ShowTab(); };
            tabTimeline.Checked += (s, e) => { timelineTab = true; ShowTab(); };
            var tabs = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 12) };
            tabs.Children.Add(tabNow);
            tabs.Children.Add(tabTimeline);
            root.Children.Add(tabs);

            BuildNow();
            BuildTimeline();
            root.Children.Add(nowHost);
            root.Children.Add(timelineHost);
            ShowTab();

            if (Ctx.IsDemo)
            {
                sample = DemoSample();
                RenderNow();
                records = ResourceTimeline.Demo(DateTime.Now, TimeSpan.FromHours(6));
                rangeIndex = 2; rangeBox.SelectedIndex = 2; windowLength = RangeLengths[2];
                ShowRecords(DateTime.Now - windowLength, DateTime.Now);
            }
            return root;
        }

        /// <summary>Switches tabs (also used by the screenshot renderer).</summary>
        public void SelectTab(bool timeline)
        {
            if (tabTimeline == null) return;
            if (timeline) tabTimeline.IsChecked = true; else tabNow.IsChecked = true;
        }

        void ShowTab()
        {
            nowHost.Visibility = timelineTab ? Visibility.Collapsed : Visibility.Visible;
            timelineHost.Visibility = timelineTab ? Visibility.Visible : Visibility.Collapsed;
            if (Ctx.IsDemo) return;
            if (timelineTab) { RefreshRecorder(); if (records.Count == 0 || DateTime.Now - loadedAt > TimeSpan.FromSeconds(30)) Load(); }
            else SampleNow();
        }

        public override void Shown()
        {
            if (Ctx.IsDemo) return;
            ShowTab();
            timer.Start();
        }

        void Tick()
        {
            var root = Root;
            if (root == null || !root.IsVisible || !Ctx.Window.IsVisible) { timer.Stop(); ReleaseSampler(); return; }
            if (Ctx.Window.WindowState == WindowState.Minimized) return;
            if (!timelineTab) { if (!paused) SampleNow(); }
            else
            {
                RefreshRecorder();
                // Following "now": bring in new records every 30 seconds.
                if (windowEnd == null && !loading && DateTime.Now - loadedAt > TimeSpan.FromSeconds(30)) Load(true);
            }
        }

        // ================================================================== right now

        void BuildNow()
        {
            sortBox = new ComboBox { Width = 202, ToolTip = "Choose a column or click its heading. Click the heading again to reverse the order." };
            AutomationProperties.SetName(sortBox, "Sort apps by");
            allBox = new CheckBox { Content = "Show every app", VerticalAlignment = VerticalAlignment.Center, ToolTip = "Otherwise the first 25 apps in the current order are listed" };
            allBox.Click += (s, e) => RenderRows();
            pauseButton = Ui.IconButton("", "Pause", TogglePause, "Ghost", "Stop updating the list every 2 seconds, so it holds still while you read it");
            var copy = Ui.IconButton("", "Copy", CopyNow, "Ghost", "Copy the list as text");
            nowHost.Children.Add(ToolsUi.Toolbar(sortBox, allBox, pauseButton, copy));
            var head = Ui.Card(Ui.Stack(8, summary, findings));
            head.Margin = new Thickness(0, 0, 0, 14);
            nowHost.Children.Add(head);
            // Keep the focused header button in the visual tree across two-second sample updates.
            nowHost.Children.Add(Ui.Card(Ui.Stack(0, HeaderRow(liveSort, RenderRows, sortBox), rows)));
            var foot = Ui.Para("Processor is a share of the whole processor (all cores), as in Task Manager. Graphics is the busiest part of the busiest card the app uses. Memory is what the app keeps for itself (Task Manager's Memory column). Network is download plus upload, and counts traffic between programs on this PC too; point at a number for each direction. Ending an app closes all of its processes at once, and anything unsaved in it is lost. Tweak Bench does not offer to end parts of Windows.", "Muted", 12);
            foot.Margin = new Thickness(0, 10, 0, 0);
            nowHost.Children.Add(foot);
            summary.Children.Add(Ui.Text("Measuring…", "Muted", false, 13));
        }

        void TogglePause()
        {
            paused = !paused;
            var parts = ((pauseButton.Content as StackPanel) ?? new StackPanel()).Children.OfType<TextBlock>().ToList();
            if (parts.Count == 2) { parts[0].Text = paused ? "" : ""; parts[1].Text = paused ? "Resume" : "Pause"; }
            pauseButton.ToolTip = paused ? "Update the list every 2 seconds again" : "Stop updating the list every 2 seconds, so it holds still while you read it";
            if (!paused) SampleNow();
        }

        void ReleaseSampler()
        {
            var s = sampler;
            sampler = null;
            if (s != null) Task.Run(() => { try { s.Dispose(); } catch (Exception) { } });
        }

        void SampleNow()
        {
            if (sampling || Ctx.IsDemo) return;
            sampling = true;
            var s = sampler ?? (sampler = new ResourceSampler());
            ResourceSample result = null;
            Task.Run(() =>
            {
                try
                {
                    result = s.Sample();
                    // The first read has no processor shares yet: read again a second later.
                    if (!result.HasCpu) { System.Threading.Thread.Sleep(1000); result = s.Sample(); }
                }
                catch (Exception ex) { AppLog.Warn("Reading the processes: " + ex.Message); }
                Ctx.OnUi(() =>
                {
                    sampling = false;
                    if (result == null || paused) return;
                    sample = result;
                    RenderNow();
                });
            });
        }

        void RenderNow()
        {
            if (sample == null) return;
            summary.Children.Clear();
            var totals = new List<string> { "Processor " + ResourceTimeline.Pct(sample.Cpu) };
            if (sample.MemTotalMb > 0) totals.Add("memory " + ResourceTimeline.Gb(sample.MemUsedMb) + " of " + ResourceTimeline.Gb(sample.MemTotalMb));
            if (!double.IsNaN(sample.NetDown)) totals.Add(ResourceTimeline.NetText(sample.NetDown, sample.NetUp));
            summary.Children.Add(Ui.Text(string.Join(" · ", totals), "Text", true, 15, true));
            foreach (var g in sample.Gpus)
            {
                var parts = new List<string>();
                if (!double.IsNaN(g.Watts)) parts.Add("drawing " + ResourceTimeline.W(g.Watts) + (!double.IsNaN(g.LimitW) ? " (limit " + ResourceTimeline.W(g.LimitW) + ")" : ""));
                if (!double.IsNaN(g.Util)) parts.Add("load " + ResourceTimeline.Pct(g.Util));
                summary.Children.Add(Ui.Text(g.Short + ": " + (parts.Count > 0 ? string.Join(", ", parts) : "no numbers"), "Text", false, 13, true));
            }
            double cardsW = sample.Gpus.Where(g => !double.IsNaN(g.Watts)).Sum(g => g.Watts);
            if (sample.Gpus.Count(g => !double.IsNaN(g.Watts)) > 1) summary.Children.Add(Ui.Text("Graphics cards together: " + ResourceTimeline.W(cardsW), "Muted", false, 12, true));
            if (sample.Gpus.All(g => double.IsNaN(g.Watts)) && Nvml.Problem != null && !Ctx.IsDemo) summary.Children.Add(Ui.Text(Nvml.Problem, "Muted", false, 12, true));
            summary.Children.Add(Ui.Text("Updated " + sample.Time.ToString("T", CultureInfo.CurrentCulture) + (paused ? " (paused)" : ""), "Muted", false, 11));

            findings.Children.Clear();
            foreach (var f in ResourceAdvice.Now(sample))
            {
                string kind = f.Kind == "bad" ? "Bad" : f.Kind == "warn" ? "Warn" : f.Kind == "good" ? "Good" : "Info";
                findings.Children.Add(Ui.Note(f.Text, kind));
            }

            RenderRows();
        }

        void RenderRows()
        {
            if (sample == null) return;
            rows.Children.Clear();
            var list = liveSort.Sort(sample.Apps).ToList();
            int shown = 0;
            foreach (var a in list)
            {
                if (allBox.IsChecked != true && shown >= 25) break;
                rows.Children.Add(AppRow(a));
                shown++;
            }
            if (shown < list.Count) rows.Children.Add(Ui.Text("Showing the first 25 of " + list.Count.ToString("N0", CultureInfo.CurrentCulture) + " apps in this order. Tick Show every app to see them all.", "Muted", false, 12));
        }

        static Grid Columns(bool actions = true)
        {
            var g = new Grid();
            // Let names and GPU labels share spare space so the actions still fit at minimum window width.
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(86) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 90, MaxWidth = 150 });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(80) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(72) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(86) });
            if (actions) g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(114) });
            return g;
        }

        static void Put(Grid g, UIElement e, int column)
        {
            Grid.SetColumn(e, column);
            var fe = e as FrameworkElement;
            if (fe != null) fe.VerticalAlignment = VerticalAlignment.Center;
            g.Children.Add(e);
        }

        static TextBlock Cell(string text, string brush = "Text", bool bold = false)
        {
            var t = Ui.Text(text, brush, bold, 13);
            t.HorizontalAlignment = HorizontalAlignment.Right;
            t.Margin = new Thickness(0, 0, 12, 0);
            return t;
        }

        static TextBlock GraphicsCell(double usage, string card)
        {
            var text = Cell(usage >= 0.5 ? ResourceTimeline.Pct(usage) + (card.Length > 0 ? " " + card : "") : "", Heat(usage, 80, 101));
            text.TextWrapping = TextWrapping.Wrap;
            text.TextAlignment = TextAlignment.Right;
            return text;
        }

        /// <summary>An app's network use: the total in the cell, each direction (or why it is not known) in the tooltip.</summary>
        TextBlock NetCell(double down, double up, string brush = null)
        {
            double total = down + up;
            bool known = !double.IsNaN(total);
            var t = Cell(!known ? "–" : total >= 0.05 ? ResourceTimeline.Mbps(total) : "", brush ?? (known ? "Text" : "Muted"));
            t.ToolTip = known ? "Download " + ResourceTimeline.Mbps(down) + ", upload " + ResourceTimeline.Mbps(up)
                : !sample.HasNet ? "Windows keeps network use per app from Windows 11 version 24H2 on; this PC has an older version"
                : !sample.HasCpu ? "Measuring…"
                : "Windows only tells an administrator this one's network use. Run Tweak Bench as administrator to see it.";
            return t;
        }

        static Grid HeaderRow(ResourceSort sort, Action render, ComboBox fallback = null)
        {
            var g = Columns(fallback != null);
            g.Margin = new Thickness(2, 0, 2, 4);
            void Sync()
            {
                string arrow = sort.Descending ? "↓" : "↑";
                string direction = sort.Descending ? "descending" : "ascending";
                foreach (Button button in g.Children)
                {
                    int i = Grid.GetColumn(button);
                    var column = (ResourceColumn)i;
                    bool active = sort.Column == column;
                    string caption = column == ResourceColumn.VideoMemory ? "VRAM" : ColumnNames[i];
                    string label = "Sort by " + ColumnNames[i].ToLowerInvariant();
                    button.Content = !active ? caption : column == ResourceColumn.App ? caption + " " + arrow : arrow + " " + caption;
                    Ui.Ref(button, Control.BackgroundProperty, active ? "Selected" : "Card2");
                    Ui.Ref(button, Control.ForegroundProperty, active ? "AccentText" : "Text");
                    button.ToolTip = active ? "Sorted " + direction + ". Click to reverse the order." : label;
                    AutomationProperties.SetName(button, label + (active ? ", currently " + direction : ""));
                    if (fallback != null) ((ComboBoxItem)fallback.Items[i]).Content = label + (active ? " " + arrow : "");
                }
                if (fallback != null) fallback.SelectedIndex = (int)sort.Column.Value;
            }
            void Select(ResourceColumn column)
            {
                sort.Select(column);
                Sync();
                render();
            }
            for (int i = 0; i < ColumnNames.Length; i++)
            {
                var column = (ResourceColumn)i;
                var button = Ui.Button(null, () => Select(column));
                button.HorizontalContentAlignment = column == ResourceColumn.App ? HorizontalAlignment.Left : HorizontalAlignment.Right;
                button.FontSize = 12;
                button.FontWeight = FontWeights.SemiBold;
                button.Padding = new Thickness(column == ResourceColumn.App ? 6 : 1, 5, 7, 5);
                button.Margin = new Thickness(0, 0, 4, 0);
                Put(g, button, i);
                if (fallback != null) fallback.Items.Add(new ComboBoxItem());
            }
            Sync();
            if (fallback != null) fallback.SelectionChanged += (s, e) =>
            {
                var column = (ResourceColumn)fallback.SelectedIndex;
                if (fallback.SelectedIndex >= 0 && column != sort.Column) Select(column);
            };
            return g;
        }

        static string Heat(double v, double warn, double bad) { return v >= bad ? "Bad" : v >= warn ? "Warn" : "Text"; }

        FrameworkElement AppRow(AppUse a)
        {
            var g = Columns();
            var name = new StackPanel { ToolTip = a.Name + " (" + a.Image + ")" };
            name.Children.Add(Ui.Text(a.Name, "Text", true, 13, true));
            name.Children.Add(Ui.Text(a.Image + (a.Processes > 1 ? " · " + a.Processes.ToString("N0", CultureInfo.CurrentCulture) + " processes" : ""), "Muted", false, 11));
            Put(g, name, 0);
            Put(g, Cell(sample.HasCpu ? ResourceTimeline.Pct(a.Cpu) : "…", Heat(a.Cpu, 25, 50), a.Cpu >= 25), 1);
            Put(g, GraphicsCell(a.Gpu, a.GpuCard), 2);
            Put(g, Cell(ResourceTimeline.Gb(a.Memory >> 20), Heat(a.Memory >> 20, 16384, 49152)), 3);
            Put(g, Cell(a.GpuMemory >= 1 << 20 ? ResourceTimeline.Gb(a.GpuMemory >> 20) : ""), 4);
            Put(g, NetCell(a.NetDown, a.NetUp), 5);

            bool open = expanded.Contains(a.Key);
            var details = Ui.Button(open ? "Hide" : "Details", () => { if (!expanded.Remove(a.Key)) expanded.Add(a.Key); RenderRows(); }, "Link", "List this app's processes");
            string why = ResourceNames.CannotEnd(a.Key, a.Procs.Any(p => p.Pid == Process.GetCurrentProcess().Id) || a.Key == "tweak bench");
            var end = Ui.Button("End", () => EndApp(a), "Danger", why ?? "Close every process of " + a.Name + " now (unsaved work in it is lost)");
            end.IsEnabled = why == null && !Ctx.IsDemo;
            if (why != null) ToolTipService.SetShowOnDisabled(end, true);
            var buttons = Ui.Row(8, details, end);
            buttons.HorizontalAlignment = HorizontalAlignment.Right;
            Put(g, buttons, 6);

            var panel = new StackPanel();
            panel.Children.Add(g);
            if (open)
            {
                var list = new StackPanel { Margin = new Thickness(0, 6, 0, 2) };
                foreach (var p in liveSort.Sort(a.Procs).Take(40))
                {
                    var pg = Columns();
                    var process = Ui.Text(p.Image + "  (process " + p.Pid.ToString(CultureInfo.InvariantCulture) + ")", "Muted", false, 12);
                    process.Margin = new Thickness(14, 0, 0, 0);
                    process.ToolTip = process.Text;
                    Put(pg, process, 0);
                    Put(pg, Cell(ResourceTimeline.Pct(p.Cpu), "Muted"), 1);
                    Put(pg, Cell(p.Gpu >= 0.5 ? ResourceTimeline.Pct(p.Gpu) : "", "Muted"), 2);
                    Put(pg, Cell(ResourceTimeline.Gb(p.Memory >> 20), "Muted"), 3);
                    Put(pg, Cell(p.GpuMemory >= 1 << 20 ? ResourceTimeline.Gb(p.GpuMemory >> 20) : "", "Muted"), 4);
                    Put(pg, NetCell(p.NetDown, p.NetUp, "Muted"), 5);
                    if (why == null && !Ctx.IsDemo)
                    {
                        var one = Ui.Button("End", () => EndProcs(a.Name + " (process " + p.Pid + ")", new[] { p }, 1), "Link", "Close only this process");
                        one.HorizontalAlignment = HorizontalAlignment.Right;
                        Put(pg, one, 6);
                    }
                    foreach (TextBlock t in pg.Children.OfType<TextBlock>()) t.FontSize = 12;
                    list.Children.Add(pg);
                }
                if (a.Procs.Count > 40) list.Children.Add(Ui.Text("and " + (a.Procs.Count - 40) + " more", "Muted", false, 12));
                panel.Children.Add(list);
            }
            var row = new Border { Child = panel, Padding = new Thickness(2, 7, 2, 7), BorderThickness = new Thickness(0, 1, 0, 0) };
            Ui.Ref(row, Border.BorderBrushProperty, "Border");
            return row;
        }

        void EndApp(AppUse a) { EndProcs(a.Name, a.Procs, a.Processes); }

        void EndProcs(string what, IEnumerable<ProcUse> procs, int count)
        {
            var list = procs.ToList();
            string message = count > 1
                ? "End " + what + "? This closes all " + count.ToString("N0", CultureInfo.CurrentCulture) + " of its processes now. Anything unsaved in it is lost."
                : "End " + what + "? It closes now, and anything unsaved in it is lost.";
            if (!Ui.Confirm(Ctx.Window, message, "End " + what)) return;
            Task.Run(() =>
            {
                string problem;
                int ended = ProcessEnder.End(list, out problem);
                Ctx.OnUi(() =>
                {
                    Ctx.SetStatus(problem == null ? "Ended " + what + "." : "Ended " + ended + " of " + list.Count + " processes of " + what + ". " + problem, problem != null);
                    SampleNow();
                });
            });
        }

        void CopyNow()
        {
            if (sample == null) return;
            var lines = new List<string> { "Tweak Bench " + Release.Version + " · what's using this PC at " + sample.Time.ToString("g", CultureInfo.CurrentCulture) };
            lines.Add("Processor " + ResourceTimeline.Pct(sample.Cpu) + ", memory " + ResourceTimeline.Gb(sample.MemUsedMb) + " of " + ResourceTimeline.Gb(sample.MemTotalMb)
                + (double.IsNaN(sample.NetDown) ? "" : ", " + ResourceTimeline.NetText(sample.NetDown, sample.NetUp)));
            foreach (var g in sample.Gpus) lines.Add(g.Short + ": " + (double.IsNaN(g.Watts) ? "" : ResourceTimeline.W(g.Watts) + ", ") + "load " + (double.IsNaN(g.Util) ? "?" : ResourceTimeline.Pct(g.Util)));
            foreach (var f in ResourceAdvice.Now(sample)) lines.Add(f.Text);
            lines.Add("");
            foreach (var a in liveSort.Sort(sample.Apps).Take(40))
                lines.Add(a.Name + " (" + a.Image + ", " + a.Processes + (a.Processes == 1 ? " process" : " processes") + "): processor " + ResourceTimeline.Pct(a.Cpu)
                    + (a.Gpu >= 0.5 ? ", graphics " + ResourceTimeline.Pct(a.Gpu) + (a.GpuCard.Length > 0 ? " on " + a.GpuCard : "") : "") + ", memory " + ResourceTimeline.Gb(a.Memory >> 20)
                    + (a.GpuMemory >= 1 << 20 ? ", video memory " + ResourceTimeline.Gb(a.GpuMemory >> 20) : "")
                    + (a.Net >= 0.05 ? ", " + ResourceTimeline.NetText(a.NetDown, a.NetUp) : ""));
            Ui.CopyText(string.Join(Environment.NewLine, lines));
            Ctx.SetStatus("The list was copied.", false);
        }

        // ================================================================== timeline

        void BuildTimeline()
        {
            // ---- the recorder
            var head = Ui.Text("Background recorder", "Text", true, 14);
            var text = Ui.Para("Every second it reads each NVIDIA card's power draw, and every 5 seconds it notes the processor, memory, graphics and network use and the apps behind them. It runs without a window or administrator rights, also while Tweak Bench is closed, starts when you sign in, and uses about as little power as Windows allows (efficiency mode). Days are compressed when they end; a day takes about 1 to 2 MB.", "Muted", 12);
            recorderBox = Ui.Style(new CheckBox { Content = "Record in the background", HorizontalAlignment = HorizontalAlignment.Left }, "Switch");
            recorderBox.IsChecked = Ctx.Settings.ResourceRecorder;
            recorderBox.Click += (s, e) => OnToggle();
            recorderText = Ui.Text("", "Muted", false, 12, true);
            keepBox = new ComboBox { Width = 170, ToolTip = "Older recordings are deleted" };
            foreach (int d in ResourceLog.KeepChoices) keepBox.Items.Add("Keep " + d + " days");
            int keepIndex = Array.IndexOf(ResourceLog.KeepChoices, Ctx.Settings.ResourceKeepDays);
            keepBox.SelectedIndex = keepIndex >= 0 ? keepIndex : 2;
            keepBox.SelectionChanged += (s, e) =>
            {
                if (keepBox.SelectedIndex < 0) return;
                Ctx.Settings.ResourceKeepDays = ResourceLog.KeepChoices[keepBox.SelectedIndex];
                Ctx.SaveSettings();
            };
            var folder = Ui.IconButton(Icons.Folder, "Open folder", OpenFolder, "Ghost", "The recordings (one file per day)");
            var card = Ui.Card(Ui.Stack(6, head, text, recorderBox, recorderText, Ui.Row(12, keepBox, folder)));
            card.Margin = new Thickness(0, 0, 0, 14);
            timelineHost.Children.Add(card);

            // ---- what to show
            rangeBox = new ComboBox { Width = 150, ToolTip = "How much time the charts show" };
            foreach (string n in RangeNames) rangeBox.Items.Add(n);
            rangeBox.SelectedIndex = rangeIndex;
            rangeBox.SelectionChanged += (s, e) =>
            {
                if (rangeBox.SelectedIndex < 0 || rangeBox.SelectedIndex == rangeIndex) return;
                rangeIndex = rangeBox.SelectedIndex;
                windowLength = RangeLengths[rangeIndex];
                windowEnd = null;
                Load();
            };
            datePicker = new DatePicker { Width = 130, SelectedDate = DateTime.Today, ToolTip = "The day to look at", DisplayDateEnd = DateTime.Today };
            timeBox = new TextBox { Width = 90, Text = DateTime.Now.AddMinutes(-30).ToString("t", CultureInfo.CurrentCulture), ToolTip = "The time to look at, for example 3:02 PM", VerticalContentAlignment = VerticalAlignment.Center };
            timeBox.KeyDown += (s, e) => { if (e.Key == Key.Enter) GoTo(); };
            var go = Ui.Button("Go", GoTo, "Ghost", "Show 30 minutes around that time");
            var earlier = Ui.IconButton("", "Earlier", () => Step(-1), "Ghost", "Move back by half the shown time");
            var later = Ui.IconButton("", "Later", () => Step(1), "Ghost", "Move forward by half the shown time");
            var refresh = Ui.IconButton(Icons.Refresh, "Refresh", () => Load(), "Ghost", "Read the recordings again");
            var copy = Ui.IconButton("", "Copy report", CopyReport, "Ghost", "The busiest moments and the apps behind them, as text");
            var lookAt = Ui.Text("Look at", "Muted", false, 12);
            timelineHost.Children.Add(ToolsUi.Toolbar(rangeBox, earlier, later, lookAt, datePicker, timeBox, go, refresh, copy));
            rangeText = Ui.Text("", "Muted", false, 12, true);
            rangeText.Margin = new Thickness(0, 0, 0, 8);
            timelineHost.Children.Add(rangeText);
            var chartCard = Ui.Card(chartHost);
            chartCard.Margin = new Thickness(0, 0, 0, 14);
            timelineHost.Children.Add(chartCard);
            timelineHost.Children.Add(detailHost);
            timelineHost.Children.Add(peakHost);
        }

        void OnToggle()
        {
            bool want = recorderBox.IsChecked == true;
            Ctx.Settings.ResourceRecorder = want;
            Ctx.SaveSettings();
            syncing = true;
            recorderBox.IsEnabled = false;
            string error = "";
            bool ok = false;
            Task.Run(() =>
            {
                try { ok = ResourceRecorderControl.Sync(want, NotificationPanel.AppExePath, Release.Version, out error); }
                catch (Exception ex) { error = ex.Message; }
                Ctx.OnUi(() =>
                {
                    syncing = false;
                    recorderBox.IsEnabled = true;
                    if (!ok && error.Length > 0) Ctx.SetStatus("Resource recorder: " + error, true);
                    else Ctx.SetStatus(want ? "The recorder is on. The timeline fills in from now." : "The recorder is off. What it recorded is kept.", false);
                    RefreshRecorder();
                });
            });
        }

        void RefreshRecorder()
        {
            if (recorderText == null || Ctx.IsDemo) { if (recorderText != null) recorderText.Text = "Recording every 5 seconds since 8:00 AM · 12 MB kept"; return; }
            if (syncing) { recorderText.Text = "Working…"; return; }
            var st = ResourceRecorderStatus.Read();
            bool running = ResourceRecorderControl.IsRunning();
            string size = ResourceTimeline.Gb(ResourceLog.Size() / 1048576.0) + " kept";
            if (running && st != null && st.State == "recording")
                recorderText.Text = "Recording every 5 seconds since " + st.Started.ToString(st.Started.Date == DateTime.Today ? "t" : "g", CultureInfo.CurrentCulture) + " · " + size + (st.LastError.Length > 0 ? " · last problem: " + st.LastError : "");
            else if (Ctx.Settings.ResourceRecorder)
                recorderText.Text = "Not running right now. It starts again when Tweak Bench opens or you sign in. · " + size;
            else
                recorderText.Text = "Off. Turn it on to start the timeline. · " + size;
        }

        void OpenFolder()
        {
            try
            {
                Directory.CreateDirectory(ResourceLog.Folder);
                Process.Start(new ProcessStartInfo("explorer.exe", "\"" + ResourceLog.Folder + "\"") { UseShellExecute = true }).Dispose();
            }
            catch (Exception ex) { Ctx.SetStatus("The folder could not be opened: " + ex.Message, true); }
        }

        void GoTo()
        {
            DateTime day = datePicker.SelectedDate ?? DateTime.Today;
            DateTime t;
            string s = (timeBox.Text ?? "").Trim();
            if (!DateTime.TryParse(day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + " " + s, CultureInfo.CurrentCulture, DateTimeStyles.AssumeLocal, out t)
                && !DateTime.TryParse(day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + " " + s, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out t))
            {
                Ctx.SetStatus("Could not read the time \"" + s + "\". Write it like " + DateTime.Today.AddHours(15).AddMinutes(2).ToString("t", CultureInfo.CurrentCulture) + ".", true);
                return;
            }
            ShowAround(t, TimeSpan.FromMinutes(30));
        }

        /// <summary>Shows <paramref name="length"/> centred on <paramref name="t"/> and picks the moment closest to it.</summary>
        void ShowAround(DateTime t, TimeSpan length)
        {
            windowLength = length;
            DateTime end = t + TimeSpan.FromTicks(length.Ticks / 2);
            windowEnd = end >= DateTime.Now ? (DateTime?)null : end;
            Load(false, t);
        }

        void Step(int direction)
        {
            DateTime end = (windowEnd ?? DateTime.Now) + TimeSpan.FromTicks(windowLength.Ticks / 2 * direction);
            windowEnd = end >= DateTime.Now ? (DateTime?)null : end;
            Load();
        }

        void Load(bool quiet = false, DateTime? pick = null)
        {
            if (Ctx.IsDemo)
            {
                DateTime dEnd = windowEnd ?? DateTime.Now;
                ShowRecords(dEnd - windowLength, dEnd, pick);
                return;
            }
            if (loading) return;
            loading = true;
            DateTime to = windowEnd ?? DateTime.Now, from = to - windowLength;
            if (!quiet) rangeText.Text = "Reading the recordings…";
            List<ResourceRecord> result = null;
            Task.Run(() =>
            {
                try { result = ResourceLog.Read(from, to); } catch (Exception ex) { AppLog.Warn("Reading the resource recordings: " + ex.Message); }
                Ctx.OnUi(() =>
                {
                    loading = false;
                    loadedAt = DateTime.Now;
                    records = result ?? new List<ResourceRecord>();
                    ShowRecords(from, to, pick);
                });
            });
        }

        void ShowRecords(DateTime from, DateTime to, DateTime? pick = null)
        {
            var inRange = records.Where(r => r.Time >= from && r.Time <= to).ToList();
            int count = Math.Max(1, Math.Min(MaxBuckets, (int)Math.Ceiling((to - from).TotalSeconds / ResourceRecorder.EverySeconds)));
            buckets = ResourceTimeline.Buckets(inRange, from, to, count);
            var palette = ResourceTimeline.TopApps(inRange, 5);
            var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var r in inRange) foreach (var a in r.Apps) names[a.Key] = a.Name;
            string hm = CultureInfo.CurrentCulture.DateTimeFormat.ShortTimePattern;
            bool shortTimes = (to - from).TotalHours <= 1.01;
            rangeText.Text = from.ToString("ddd d MMM, " + hm, CultureInfo.CurrentCulture) + " to " + to.ToString((from.Date == to.Date ? "" : "ddd d MMM, ") + hm, CultureInfo.CurrentCulture)
                + (windowEnd == null ? " (now; updates every 30 seconds)" : "") + " · " + inRange.Count.ToString("N0", CultureInfo.CurrentCulture) + " readings";

            chartHost.Children.Clear();
            detailHost.Children.Clear();
            peakHost.Children.Clear();
            if (inRange.Count == 0)
            {
                string why = !Ctx.Settings.ResourceRecorder && !Ctx.IsDemo ? "Nothing was recorded in this time. Turn on Record in the background above, and the timeline fills in from then on."
                    : ResourceLog.FirstDay() == null ? "Nothing has been recorded yet. The first readings appear within a minute."
                    : "Nothing was recorded in this time: the PC was asleep or off, or the recorder was off.";
                chartHost.Children.Add(Ui.Note(why, "Info"));
                chart = null;
                return;
            }
            chart = new ResourceChart(buckets, ResourceTimeline.Cards(inRange), palette, names, shortTimes, ShowBucket);
            chartHost.Children.Add(chart.Root);

            // Busiest moments: each opens the half hour around it.
            var peaks = ResourceTimeline.Peaks(inRange, 3, TimeSpan.FromTicks(Math.Max(TimeSpan.FromMinutes(2).Ticks, (to - from).Ticks / 20)));
            if (peaks.Count > 0)
            {
                var list = new StackPanel();
                foreach (var p in peaks.OrderBy(p => p.Kind == "power" ? 0 : p.Kind == "cpu" ? 1 : 2).ThenByDescending(p => p.Kind == "power" ? p.Record.PeakWatts : p.Kind == "cpu" ? p.Record.Cpu : p.Record.MemUsedMb))
                {
                    var rec = p.Record;
                    var line = new StackPanel();
                    var link = Ui.Button(ResourceTimeline.When(rec.Time, (to - from).TotalHours > 20 ? "ddd" : null) + "   " + p.Title, () => PickRecord(rec, from, to), "Link", "Show every app at this moment");
                    link.HorizontalAlignment = HorizontalAlignment.Left;
                    line.Children.Add(link);
                    foreach (var a in ResourceTimeline.Notable(rec, 3))
                    {
                        var t = Ui.Text("   " + ResourceTimeline.AppLine(a), "Muted", false, 12, true);
                        line.Children.Add(t);
                    }
                    var row = new Border { Child = line, Padding = new Thickness(2, 6, 2, 6), BorderThickness = new Thickness(0, 1, 0, 0) };
                    Ui.Ref(row, Border.BorderBrushProperty, "Border");
                    list.Children.Add(row);
                }
                peakHost.Children.Add(ToolsUi.GroupCard("Busiest moments", "The highest card power, processor and memory use in this time, with the apps that used the most then. Click one to see every app at that moment.", new UIElement[] { list }));
            }

            if (pick.HasValue)
            {
                var near = inRange.OrderBy(r => Math.Abs((r.Time - pick.Value).TotalSeconds)).First();
                PickRecord(near, from, to);
            }
        }

        void PickRecord(ResourceRecord r, DateTime from, DateTime to)
        {
            if (chart != null && buckets.Count > 0)
            {
                int i = buckets.FindIndex(b => r.Time >= b.Start && r.Time < b.End);
                if (i < 0) i = buckets.Count - 1;
                chart.Select(i);
            }
            ShowMoment(r, null);
        }

        void ShowBucket(int i)
        {
            if (i < 0 || i >= buckets.Count || buckets[i].Peak == null) return;
            ShowMoment(buckets[i].Peak, buckets[i]);
        }

        /// <summary>Every recorded app at one moment (and, for a bar that covers several readings, its averages).</summary>
        void ShowMoment(ResourceRecord r, ResourceBucket b)
        {
            detailHost.Children.Clear();
            var panel = new StackPanel();
            var lines = ResourceTimeline.Describe(r);
            panel.Children.Add(Ui.Text(lines[1], "Text", true, 13, true));
            foreach (string l in lines.Skip(2).TakeWhile(l => !l.StartsWith("   ", StringComparison.Ordinal))) panel.Children.Add(Ui.Text(l, "Text", false, 13, true));
            var apps = new StackPanel();
            var headings = HeaderRow(momentSort, () => RenderMomentApps(apps, r));
            headings.Margin = new Thickness(2, 10, 2, 4);
            panel.Children.Add(headings);
            panel.Children.Add(apps);
            RenderMomentApps(apps, r);
            string blurb = "The apps that used the most processor, graphics, memory or network at this moment (smaller ones are only in the totals)."
                + (b != null && b.Count > 1 ? " This bar covers " + b.Count + " readings from " + b.Start.ToString("T", CultureInfo.CurrentCulture) + " to " + b.End.ToString("T", CultureInfo.CurrentCulture) + "; this is the one with the highest card power." : "");
            detailHost.Children.Add(ToolsUi.GroupCard("At " + ResourceTimeline.When(r.Time, "ddd d MMM"), blurb, new UIElement[] { panel }));
        }

        void RenderMomentApps(StackPanel panel, ResourceRecord r)
        {
            panel.Children.Clear();
            foreach (var a in momentSort.Sort(r.Apps))
            {
                var row = Columns(false);
                var name = new StackPanel();
                name.Children.Add(Ui.Text(a.Name, "Text", true, 13, true));
                name.Children.Add(Ui.Text(a.Key + (a.Procs > 1 ? " · " + a.Procs.ToString("N0", CultureInfo.CurrentCulture) + " processes" : ""), "Muted", false, 11));
                Put(row, name, 0);
                Put(row, Cell(ResourceTimeline.Pct(a.Cpu), Heat(a.Cpu, 25, 50), a.Cpu >= 25), 1);
                Put(row, GraphicsCell(a.Gpu, a.Card), 2);
                Put(row, Cell(ResourceTimeline.Gb(a.MemMb), Heat(a.MemMb, 16384, 49152)), 3);
                Put(row, Cell(a.VramMb > 0 ? ResourceTimeline.Gb(a.VramMb) : ""), 4);
                var net = Cell(a.Net >= 0.05 ? ResourceTimeline.Mbps(a.Net) : "");
                if (a.Net >= 0.05) net.ToolTip = "Download " + ResourceTimeline.Mbps(a.NetDown) + ", upload " + ResourceTimeline.Mbps(a.NetUp);
                Put(row, net, 5);
                var border = new Border { Child = row, Padding = new Thickness(2, 5, 2, 5), BorderThickness = new Thickness(0, 1, 0, 0) };
                Ui.Ref(border, Border.BorderBrushProperty, "Border");
                panel.Children.Add(border);
            }
        }

        void CopyReport()
        {
            DateTime to = windowEnd ?? DateTime.Now, from = to - windowLength;
            var inRange = records.Where(r => r.Time >= from && r.Time <= to).ToList();
            Ui.CopyText(ResourceTimeline.Report(inRange, from, to, "Tweak Bench " + Release.Version + " resource report"));
            Ctx.SetStatus("The report was copied.", false);
        }

        // ================================================================== demo

        static ResourceSample DemoSample()
        {
            var s = new ResourceSample { Time = DateTime.Now, HasCpu = true, Cpu = 71.4, MemUsedMb = 92160, MemTotalMb = 129024, HasNet = true, NetDown = 214, NetUp = 14.2 };
            s.Gpus.Add(new GpuReading { Name = "NVIDIA GeForce RTX 5090", Watts = 61.2, LimitW = 400, Util = 7 });
            s.Gpus.Add(new GpuReading { Name = "NVIDIA GeForce RTX 3070", Watts = 147.8, LimitW = 150, Util = 98 });
            s.Gpus.Add(new GpuReading { Name = "AMD Radeon(TM) Graphics", Util = 4 });
            Func<string, string, string, double, double, string, long, long, int, double, double, AppUse> app = (key, name, image, cpu, gpu, card, memMb, vramMb, procs, down, up) =>
            {
                var a = new AppUse { Key = key, Name = name, Image = image, Cpu = cpu, Gpu = gpu, GpuCard = card, Memory = memMb << 20, GpuMemory = vramMb << 20, Processes = procs, NetDown = down, NetUp = up };
                for (int i = 0; i < procs; i++) a.Procs.Add(new ProcUse { Pid = 4000 + 17 * i, Image = image, Cpu = cpu / procs, Memory = (memMb << 20) / procs, NetDown = down / procs, NetUp = up / procs });
                return a;
            };
            s.Apps.Add(app("chrome", "Chrome", "chrome.exe", 46.2, 3, "Radeon Graphics", 69632, 410, 221, 201, 12.6));
            s.Apps.Add(app("unrealeditor", "Unreal Editor", "UnrealEditor.exe", 11.8, 97, "RTX 3070", 14336, 6900, 1, 0, 0));
            s.Apps.Add(app("claude", "Claude", "claude.exe", 3.1, 2, "Radeon Graphics", 2410, 160, 18, 1.2, 0.4));
            s.Apps.Add(app("svchost", "Windows services", "svchost.exe", 1.9, 0, "", 3150, 0, 96, double.NaN, double.NaN));
            s.Apps.Add(app("msmpeng", "Microsoft Defender", "MsMpEng.exe", 1.1, 0, "", 610, 0, 1, double.NaN, double.NaN));
            s.Apps.Add(app("dwm", "Desktop Window Manager", "dwm.exe", 0.7, 6, "RTX 5090", 420, 900, 1, double.NaN, double.NaN));
            s.Apps.Add(app("explorer", "File Explorer", "explorer.exe", 0.4, 0, "", 380, 40, 1, 0, 0));
            return s;
        }
    }
}
