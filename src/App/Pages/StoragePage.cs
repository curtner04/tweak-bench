using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using TweakBench.Core;
using TweakBench.Tools;

namespace TweakBench.App
{
    public sealed partial class StoragePage : PageBase
    {
        public override string Id => "storage";
        public override string Title => "Storage Lens";
        public override string Subtitle => "See what fills each drive. Inspect files and check what an app might still need before cleanup.";
        public override string Glyph => "\uEDA2";
        public bool Applying { get; private set; }

        enum View { Folders, Largest, Types, Review, Apps, Checks, Cleanup, Issues }
        static readonly string[] Titles = { "Folders", "Largest", "Types", "Review", "Apps & games", "Checks", "Cleanup", "Issues" };
        readonly List<RadioButton> tabs = new List<RadioButton>();
        readonly ListBox list = new ListBox { Height = 350, BorderThickness = new Thickness(0), Background = System.Windows.Media.Brushes.Transparent };
        readonly TextBlock comparison = Ui.Para("", "Muted", 12.5);
        readonly StackPanel options = new StackPanel();
        readonly WrapPanel volumes = new WrapPanel();
        readonly TextBox location = new TextBox { MinWidth = 110, ToolTip = "Full local folder path" };
        readonly TextBox filter = Ui.Style(new TextBox { Tag = "Filter by name or path", Width = 222 }, "Search");
        readonly CheckBox accurate = new CheckBox { Content = "Size on disk", ToolTip = "Slower. Measure allocation and count hard links once." };
        readonly ComboBox minimum = new ComboBox { ItemsSource = new[] { "Any size", "10 MB+", "100 MB+", "1 GB+" }, SelectedIndex = 0 };
        readonly CheckBox old = new CheckBox { Content = "Modified 90+ days ago", ToolTip = "Files only. Modification is not activity." };
        readonly CheckBox directories = new CheckBox { Content = "Folders only" };
        readonly TextBlock progress = Ui.Text("", "AccentText", false, 12.5);
        readonly TextBlock totals = Ui.Para("", "Muted", 12.5), hint = Ui.Para("", "Muted", 12.5);
        readonly TextBlock count = Ui.Text("", "Muted", false, 12);
        readonly DispatcherTimer pulse = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(650) };
        readonly DispatcherTimer delay = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(230) };
        readonly List<string> warnings = new List<string>();
        readonly HashSet<LensEntry> expanded = new HashSet<LensEntry>();
        readonly Dictionary<LensEntry, LensEntry[]> listings = new Dictionary<LensEntry, LensEntry[]>();
        readonly HashSet<LensEntry> loading = new HashSet<LensEntry>();
        readonly HashSet<LensEntry> selected = new HashSet<LensEntry>();
        Button scan, stop, previous, next, compare;
        LensDrive[] baseline;
        DateTime measured;
        bool measuring;
        FrameworkElement inputs;
        LensDrive[] drives = Array.Empty<LensDrive>();
        LensScan[] scans = Array.Empty<LensScan>();
        LensReview review = new LensReview();
        LensFinding[] findings = Array.Empty<LensFinding>();
        LensEntry[] candidates = Array.Empty<LensEntry>();
        LensApp[] apps;
        LensEvidence duplicates, references;
        LensPlan plan;
        LensReport report;
        CancellationTokenSource job, browse = new CancellationTokenSource();
        volatile string activity;
        View view;
        bool scanning, partial, refreshing, drivesLoading;
        int page, ticks;
        const int PageSize = 250;

        public StoragePage(UiContext context) : base(context) { }

        static WrapPanel Flow(params FrameworkElement[] items)
        {
            var wrap = new WrapPanel();
            foreach (var item in items)
            {
                item.Margin = new Thickness(0, 0, 10, 6);
                item.VerticalAlignment = VerticalAlignment.Center;
                wrap.Children.Add(item);
            }
            return wrap;
        }

        protected override FrameworkElement Build()
        {
            var root = new StackPanel();
            var pathBar = new DockPanel();
            scan = Ui.Button("Scan", Start, "Primary");
            stop = Ui.Button("Stop", Stop, "Ghost");
            var buttons = Ui.Row(7, Ui.Button("Browse…", Browse, "Ghost"), accurate, scan);
            accurate.VerticalAlignment = VerticalAlignment.Center;
            buttons.Margin = new Thickness(9, 0, 0, 0);
            DockPanel.SetDock(buttons, Dock.Right);
            pathBar.Children.Add(buttons);
            location.Text = Ctx.IsDemo ? @"C:\" : Path.GetPathRoot(Environment.SystemDirectory);
            location.KeyDown += (s, e) => { if (e.Key == Key.Enter) { e.Handled = true; Start(); } };
            System.Windows.Automation.AutomationProperties.SetName(location, "Local drive or folder");
            pathBar.Children.Add(location);
            compare = Ui.Button("Measure changes", Measure, "Link", "Record drive and bin totals before using another app. Compare when you return.");
            var quick = Flow(Ui.Button("All fixed drives", ScanAll, "Small"),
                Ui.Button("Temp", () => SetPath(Path.GetTempPath()), "Small"),
                Ui.Button("Downloads", () => SetPath(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads")), "Small"),
                Ui.Button("Windows Storage", () => Shell("ms-settings:storagesense"), "Link"),
                Ui.Button("Recycle Bin", () => Shell("shell:RecycleBinFolder"), "Link"),
                Ui.Button("Refresh drives", RefreshDrives, "Link"), compare);
            inputs = Ui.Stack(9, volumes, pathBar, quick);
            var status = new DockPanel();
            DockPanel.SetDock(stop, Dock.Right);
            status.Children.Add(stop);
            status.Children.Add(Ui.Stack(3, totals, progress));
            comparison.Visibility = Visibility.Collapsed;
            root.Children.Add(Ui.Card(Ui.Stack(2, inputs, comparison, status), new Thickness(14, 12, 14, 10)));

            var strip = new WrapPanel();
            foreach (var title in Titles)
            {
                var target = (View)tabs.Count;
                var tab = Ui.Style(new RadioButton { GroupName = "storageTabs", Content = title }, "TabBtn");
                tabs.Add(tab);
                tab.Checked += (s, e) => Select(target);
                strip.Children.Add(tab);
            }
            root.Children.Add(strip);
            filter.TextChanged += (s, e) => { delay.Stop(); delay.Start(); };
            delay.Tick += (s, e) => { delay.Stop(); First(); };
            minimum.SelectionChanged += (s, e) => First();
            old.Click += (s, e) => First();
            directories.Click += (s, e) => First();
            System.Windows.Automation.AutomationProperties.SetName(filter, "Filter storage results");
            var filters = Flow(filter, minimum, directories, old, Ui.Button("Reset", ResetFilters, "Link"));
            filters.Margin = new Thickness(0, 10, 0, 0);
            root.Children.Add(filters);
            root.Children.Add(options);
            hint.Margin = new Thickness(0, 1, 0, 8);
            root.Children.Add(hint);
            list.SetResourceReference(ItemsControl.ItemTemplateProperty, "LensRow");
            list.SetResourceReference(ItemsControl.ItemContainerStyleProperty, "LensItem");
            ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
            ScrollViewer.SetVerticalScrollBarVisibility(list, ScrollBarVisibility.Auto);
            VirtualizingPanel.SetVirtualizationMode(list, VirtualizationMode.Recycling);
            VirtualizingPanel.SetScrollUnit(list, ScrollUnit.Pixel);
            list.AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler(RowClick));
            list.KeyDown += (s, e) =>
            {
                if (e.Key == Key.Enter && list.SelectedItem is Row row && row.Folder != null && e.OriginalSource is ListBoxItem)
                { e.Handled = true; Toggle(row.Folder); }
            };
            previous = Ui.Button("Previous", () => { if (page > 0) page--; Render(); ScrollFirst(); }, "Small");
            next = Ui.Button("Next", () => { page++; Render(); ScrollFirst(); }, "Small");
            var footer = Ui.Row(10, previous, next, count);
            root.Children.Add(Ui.Card(Ui.Stack(6, list, footer), new Thickness(6, 2, 6, 8)));
            pulse.Tick += (s, e) =>
            {
                if (job == null || job.IsCancellationRequested) return;
                progress.Text = activity;
                if (!scanning) return;
                UpdateTotals();
                if (++ticks % 3 == 0 && view <= View.Types && list.IsVisible) Render();
            };
            Ctx.Window.Closed += (s, e) => { pulse.Stop(); delay.Stop(); job?.Cancel(); browse.Cancel(); };
            tabs[0].IsChecked = true;
            UpdateTotals();
            return root;
        }

        public override void Shown()
        {
            if (!Ctx.IsDemo && job == null) RefreshDrives();
        }

        void Stop()
        {
            job?.Cancel();
            CancelListing();
            stop.IsEnabled = false;
            progress.Text = job == null ? "Stopped loading files. Collapse and expand to retry." : "Stopping…";
            if (job == null) Render();
        }

        void CancelListing()
        {
            browse.Cancel();
            browse = new CancellationTokenSource();
            loading.Clear();
            UpdateStop();
        }

        void UpdateStop()
        {
            stop.Visibility = Visible(job != null || loading.Count > 0);
            stop.IsEnabled = job == null || !job.IsCancellationRequested;
        }

        void Measure()
        {
            measuring = true;
            LensDrive[] sample = null;
            Run("Measuring drive space", token => sample = LensDrive.Read(token), () =>
            {
                drives = sample;
                ShowDrives();
                comparison.Visibility = Visibility.Visible;
                if (baseline == null)
                {
                    baseline = sample;
                    measured = DateTime.Now;
                    comparison.Text = "Space recorded at " + measured.ToString("g") + ". After using an uninstaller or manager, choose Compare now.";
                    compare.Content = "Compare now";
                }
                else
                {
                    comparison.Text = measured.ToString("g") + " → " + DateTime.Now.ToString("g") + "\n" + LensDrive.Compare(baseline, sample);
                    compare.Content = "Measure changes";
                    baseline = null;
                }
            });
        }

        void RefreshDrives()
        {
            if (drivesLoading || Ctx.IsDemo) return;
            drivesLoading = true;
            LensDrive[] snapshot = null;
            Ctx.RunInBackground("Checking drive space", () => snapshot = LensDrive.Read(), () =>
            {
                drivesLoading = false;
                if (measuring) return;
                drives = snapshot;
                ShowDrives();
            }, ex => { drivesLoading = false; Error(ex.Message); });
        }

        void ShowDrives()
        {
            volumes.Children.Clear();
            foreach (var d in drives)
            {
                var label = Ui.Text(d.Root + "    " + Size(d.Free) + " free of " + Size(d.Total), "Text", true, 13);
                var bar = new ProgressBar { Maximum = 1, Value = d.Total > 0 && d.Free >= 0 ? 1.0 - (double)d.Free / d.Total : 0, Height = 5 };
                var bin = Ui.Text(d.BinCount < 0 ? "Recycle Bin unavailable" : "Bin   " + d.BinCount.ToString("N0") + " items  ·  " + Size(d.BinBytes), "Muted", false, 11.5);
                var button = Ui.Button(Ui.Stack(4, label, bar, bin), () => SetPath(d.Root), "Ghost", "Select " + d.Root + " for a scan");
                button.Padding = new Thickness(10, 6, 10, 6);
                button.Margin = new Thickness(0, 0, 8, 3);
                volumes.Children.Add(button);
            }
        }

        void SetPath(string path) { location.Text = path; location.Focus(); }
        void Browse()
        {
            if (Ctx.IsDemo) return;
            using (var picker = new System.Windows.Forms.FolderBrowserDialog { Description = "Choose a local folder to scan", ShowNewFolderButton = false })
                if (picker.ShowDialog() == System.Windows.Forms.DialogResult.OK) SetPath(picker.SelectedPath);
        }

        void Start() { BeginScan(new[] { location.Text.Trim().Trim('"') }); }
        void ScanAll()
        {
            var roots = drives.Where(d => d.Fixed && d.Total > 0)
                .GroupBy(d => string.IsNullOrEmpty(d.VolumeId) ? d.Root : d.VolumeId)
                .Select(g => g.First().Root).ToArray();
            BeginScan(roots);
        }

        void BeginScan(string[] paths)
        {
            if (job != null || plan != null || Ctx.IsDemo) return;
            if (paths.Length == 0) { Error("No ready fixed drives. Refresh drives or enter a local path."); return; }
            try { scans = paths.Select(path => new LensScan(path, accurate.IsChecked == true)).ToArray(); }
            catch (Exception ex) { Error(ex.Message); return; }
            CancelListing();
            warnings.Clear(); expanded.Clear(); listings.Clear(); loading.Clear(); selected.Clear();
            review = new LensReview();
            findings = Array.Empty<LensFinding>();
            candidates = Array.Empty<LensEntry>();
            duplicates = references = null;
            plan = null;
            showReport = showReferences = false;
            showLibrary = true;
            reviewKind = null;
            library = Array.Empty<LensEntry>();
            dependencyHits.Clear();
            scanning = true; partial = false;
            foreach (var tree in scans) expanded.Add(tree.Root);
            tabs[(int)View.Folders].IsChecked = true;
            ResetFilters();
            Run("Scanning storage", token =>
            {
                foreach (var tree in scans)
                {
                    if (token.IsCancellationRequested) break;
                    try { tree.Run(token, review.Observe); }
                    catch (Exception ex)
                    {
                        partial = true;
                        lock (warnings) warnings.Add(tree.Root.Path + " — " + ex.Message);
                    }
                }
                partial |= token.IsCancellationRequested;
                findings = review.Findings();
                candidates = review.Choices;
                library = review.ReferenceCandidates.OrderByDescending(f => f.Bytes).ToArray();
            }, () =>
            {
                scanning = false;
                if (!partial) foreach (var folder in expanded.ToArray()) LoadFiles(folder);
                progress.Text = (partial ? "Incomplete   ·   " : "Results for   ") + string.Join(", ", scans.Select(s => s.Root.Path));
                progress.ToolTip = progress.Text;
                UpdateTotals();
                RefreshDrives();
            });
        }

        void UpdateTotals()
        {
            if (scans.Length == 0)
            {
                totals.Text = "Choose a drive or folder, then Scan. For installed software, open Apps & games.";
                return;
            }
            long issues = scans.Sum(t => t.Root.Issues);
            lock (warnings) issues += warnings.Count;
            totals.Text = (scanning ? "Scanning" : partial ? "Partial scan" : "Scan finished") + "   ·   " +
                Files(scans.Sum(t => t.Root.Files)) + "   ·   " + Size(scans.Sum(t => t.Root.Bytes)) + " logical   ·   " +
                (scans[0].Accurate ? Size(scans.Sum(t => t.Root.Allocated)) + " allocated" : "Fast estimate including linked names") +
                (issues == 0 ? "" : "   ·   " + issues.ToString("N0") + " issues, totals incomplete");
            if (scanning) progress.Text = scans.Sum(t => t.Visited).ToString("N0") + " entries  ·  " + scans.FirstOrDefault(t => !t.Done)?.CurrentPath;
        }

        void Run(string name, Action<CancellationToken> work, Action finished)
        {
            if (job != null || Ctx.IsDemo) return;
            job = new CancellationTokenSource();
            var token = job.Token;
            progress.ToolTip = null;
            progress.Text = activity = name + "…";
            pulse.Start();
            Controls();
            Ctx.RunInBackground(name, () => work(token), () => End(null), End);
            void End(Exception error)
            {
                pulse.Stop();
                job.Dispose(); job = null;
                progress.Text = token.IsCancellationRequested ? "Stopped." : "";
                Applying = previewing = measuring = false;
                if (error == null) finished();
                else
                {
                    if (scanning) { scanning = false; partial = true; UpdateTotals(); }
                    if (!(error is OperationCanceledException)) Error(error.Message);
                }
                Controls();
                Render();
            }
        }

        void Error(string message)
        {
            progress.Text = message;
            progress.ToolTip = message;
            Ctx.SetStatus(message, true);
        }

        void Select(View target)
        {
            view = target;
            ResetFilters();
        }

        void ResetFilters()
        {
            if (view == View.Review) reviewKind = null;
            if (view == View.Apps) olderGames = false;
            refreshing = true;
            filter.Text = "";
            minimum.SelectedIndex = 0;
            old.IsChecked = directories.IsChecked = false;
            delay.Stop();
            refreshing = false;
            First();
            Controls();
        }

        void First() { if (!refreshing) { page = 0; Render(); ScrollFirst(); } }
        void ScrollFirst() { if (list.Items.Count > 0) list.ScrollIntoView(list.Items[0]); }
        static string Files(long n) => n.ToString("N0") + (n == 1 ? " file" : " files");
        static string Size(long n) => n < 0 ? "Unknown" : Cmd.FormatSize(n);
        static string Date(DateTime utc) => utc == DateTime.MinValue ? "unknown" : utc.ToLocalTime().ToString("d");
        static Visibility Visible(bool show) => show ? Visibility.Visible : Visibility.Collapsed;

        // Use Explorer with normal rights and a previously verified folder. No registry or manifest command lines.
        void Shell(string argument)
        {
            if (Ctx.IsDemo) return;
            string exe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
            if (!NormalRights.Start(exe, argument, out string why)) Error("Could not open Explorer. " + why);
        }

        void Open(Row row)
        {
            string folder = row.Directory ? row.PathText : Path.GetDirectoryName(row.PathText);
            if (!LensScan.IsLocalPath(folder, true)) { Error("This folder is no longer available as a local, ordinary folder."); return; }
            Shell(Cmd.Arg(folder));
        }
    }
}
