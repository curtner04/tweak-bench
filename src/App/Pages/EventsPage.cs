using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using TweakBench.Tools;

namespace TweakBench.App
{
    /// <summary>
    /// Event viewer: reads the System and Application logs (read-only) and explains them in plain words. "What matters" shows the
    /// problems the analyzer found (crashes, freezes, restarts that did not come back, hardware/graphics/disk errors, crashing apps)
    /// with what happened, the likely cause and what to do; "All events" lists every event with a plain-English title and filters.
    /// </summary>
    public sealed class EventsPage : PageBase
    {
        static readonly int[] RangeDays = { 1, 3, 7, 30 };
        static readonly string[] RangeNames = { "Last 24 hours", "Last 3 days", "Last 7 days", "Last 30 days" };
        const int PageSize = 100;
        const int StartsShown = 12;
        static readonly TimeSpan Stale = TimeSpan.FromMinutes(10);

        int range = 2;
        bool allTab;
        bool loading, loadingInfo;
        int loadGen;
        PcFacts facts;
        DateTime loadedAt, from, to;
        EventAnalysis analysis;
        List<LogEvent> keyEvents = new List<LogEvent>();
        List<LogEvent> infoEvents;
        List<string> problems = new List<string>();
        TimeSpan took;
        readonly Dictionary<string, EventExplanation> explained = new Dictionary<string, EventExplanation>();
        EventAcks acks;

        EventAcks Acks { get { return acks ?? (acks = EventAcks.Load()); } }

        readonly ContentControl host = new ContentControl();
        RadioButton tabMatters, tabAll;
        ComboBox rangeBox;
        Button refreshButton, copyButton, openButton;
        TextBlock stateText;

        // "All events"
        FrameworkElement allView;
        CheckBox errorsBox, warningsBox, infoBox, harmlessBox;
        ComboBox logBox;
        TextBox searchBox;
        TextBlock countText;
        StackPanel listHost;
        Button moreButton;
        DispatcherTimer searchTimer;
        int shown = PageSize;
        bool smallerOpen, allStartsShown;

        public EventsPage(UiContext ctx) : base(ctx) { }

        public override string Id { get { return "events"; } }
        public override string Title { get { return "Event viewer"; } }
        public override string Subtitle { get { return "Why your PC crashed, froze or restarted, in plain words, from what Windows recorded."; } }
        public override string Glyph { get { return ""; } }

        protected override FrameworkElement Build()
        {
            var root = new StackPanel();
            var intro = Ui.Para("\"What matters\" picks out what is worth your attention; \"All events\" has everything Windows logged. Reading the logs changes nothing.", "Muted", 13);
            intro.Margin = new Thickness(0, 0, 0, 10);
            root.Children.Add(intro);

            tabMatters = new RadioButton { Content = "What matters", GroupName = "eventTabs", IsChecked = true };
            tabAll = new RadioButton { Content = "All events", GroupName = "eventTabs" };
            Ui.Style(tabMatters, "TabBtn"); Ui.Style(tabAll, "TabBtn");
            tabMatters.Checked += (s, e) => { allTab = false; Rebuild(); };
            tabAll.Checked += (s, e) => { allTab = true; Rebuild(); };
            var tabs = new StackPanel { Orientation = Orientation.Horizontal };
            tabs.Children.Add(tabMatters);
            tabs.Children.Add(tabAll);

            rangeBox = new ComboBox { Width = 150, ToolTip = "How far back to look" };
            foreach (string n in RangeNames) rangeBox.Items.Add(n);
            rangeBox.SelectedIndex = range;
            rangeBox.SelectionChanged += (s, e) =>
            {
                if (rangeBox.SelectedIndex < 0 || rangeBox.SelectedIndex == range) return;
                range = rangeBox.SelectedIndex;
                infoEvents = null;
                Load();
            };
            refreshButton = Ui.IconButton(Icons.Refresh, "Refresh", Load, "Ghost", "Read the logs again");
            copyButton = Ui.IconButton("", "Copy report", CopyReport, "Ghost", "Copy \"What matters\" as text, to paste into a message or a support request");
            openButton = Ui.IconButton("", "Windows Event Viewer", OpenEventViewer, "Ghost", "Open the classic Windows Event Viewer");
            stateText = Ui.Text("", "Muted", false, 12);
            root.Children.Add(ToolsUi.Toolbar(tabs, rangeBox, refreshButton, copyButton, openButton, stateText));
            root.Children.Add(host);
            Rebuild();
            return root;
        }

        /// <summary>Switches between "What matters" and "All events" (also used by the screenshot renderer).</summary>
        public void SelectTab(bool all)
        {
            if (tabAll == null) return;
            if (all) tabAll.IsChecked = true; else tabMatters.IsChecked = true;
        }

        public override void Shown()
        {
            if (loading) return;
            if (analysis == null || DateTime.Now - loadedAt > Stale) Load();
        }

        // ------------------------------------------------------------------ loading

        void Load()
        {
            if (loading) return;
            loading = true;
            loadGen++;
            infoEvents = null;
            loadingInfo = false;
            to = DateTime.Now;
            from = to.AddDays(-RangeDays[range]);
            DateTime f = from, t = to;
            UpdateToolbar();
            stateText.Text = "Reading the System and Application logs…";
            if (analysis == null) Rebuild();
            if (Ctx.IsDemo)
            {
                keyEvents = EventSamples.Demo(t).Where(e => e.Time >= f).ToList();
                problems = new List<string>();
                analysis = EventAnalyzer.Analyze(keyEvents, f, t, EventSamples.DemoFacts());
                took = TimeSpan.Zero;
                Loaded();
                return;
            }
            EventReadResult read = null;
            EventAnalysis result = null;
            Ctx.RunInBackground("Reading the event logs", () =>
            {
                read = EventLogSource.Read(f, false, EventsLimits.AnalysisPerLog, true, CancellationToken.None);
                if (facts == null) facts = PcFacts.Read();
                result = EventAnalyzer.Analyze(read.Events, f, t, facts);
            }, () =>
            {
                keyEvents = read.Events;
                problems = read.Problems;
                took = read.Took;
                analysis = result;
                Loaded();
            }, ex =>
            {
                loading = false;
                UpdateToolbar();
                stateText.Text = "";
                Ctx.SetStatus("The event logs could not be read: " + ex.Message, true);
                Rebuild();
            });
        }

        void Loaded()
        {
            loading = false;
            loadedAt = DateTime.Now;
            IndexGroups();
            stateText.Text = "Read " + keyEvents.Count.ToString("N0", CultureInfo.CurrentCulture) + " events" + (took > TimeSpan.Zero ? " in " + took.TotalSeconds.ToString("0.0", CultureInfo.CurrentCulture) + " s" : "")
                + " · updated " + loadedAt.ToString("t", CultureInfo.CurrentCulture);
            UpdateToolbar();
            shown = PageSize;
            if (infoBox != null && infoBox.IsChecked == true) LoadInformation();
            Rebuild();
        }

        void LoadInformation()
        {
            if (loadingInfo || infoEvents != null) return;
            loadingInfo = true;
            int g = loadGen;
            DateTime f = from;
            if (Ctx.IsDemo)
            {
                infoEvents = EventSamples.Demo(to).Where(e => e.Time >= f).ToList();
                loadingInfo = false;
                RefreshList();
                return;
            }
            EventReadResult read = null;
            RefreshList();
            // A read that belongs to an earlier load (the range changed, or Refresh) is dropped when it finishes.
            Ctx.RunInBackground("Reading information events", () => read = EventLogSource.Read(f, true, EventsLimits.AllPerLog, false, CancellationToken.None), () =>
            {
                if (g != loadGen) return;
                loadingInfo = false;
                infoEvents = read.Events;
                foreach (string p in read.Problems) if (!problems.Contains(p)) problems.Add(p);
                RefreshList();
            }, ex =>
            {
                if (g != loadGen) return;
                loadingInfo = false;
                Ctx.SetStatus("Information events could not be read: " + ex.Message, true);
                RefreshList();
            });
        }

        void UpdateToolbar()
        {
            if (rangeBox == null) return;
            rangeBox.IsEnabled = !loading;
            refreshButton.IsEnabled = !loading;
            copyButton.IsEnabled = !loading && analysis != null;
        }

        // Repeated problems decide their importance from the whole group (a crash while Windows closes apps is only for information);
        // their events show the same importance in "All events" so the two tabs agree.
        static readonly string[] GroupKinds = { "app", "service", "update-failed", "update-check", "disk", "hardware", "graphics", "memory", "memory-test", "thermal", "dump", "other" };

        EventExplanation Explain(LogEvent e)
        {
            EventExplanation x;
            if (explained.TryGetValue(e.Key, out x)) return x;
            x = EventKnowledge.Explain(e);
            Importance group;
            if (x.Known && groupImportance.TryGetValue(e.Key, out group)) x.Importance = group;
            explained[e.Key] = x;
            return x;
        }

        readonly Dictionary<string, Importance> groupImportance = new Dictionary<string, Importance>();

        void IndexGroups()
        {
            explained.Clear();
            groupImportance.Clear();
            if (analysis == null) return;
            foreach (var inc in analysis.Incidents.Where(i => Array.IndexOf(GroupKinds, i.Kind) >= 0))
                foreach (var e in inc.Evidence) groupImportance[e.Key] = inc.Importance;
        }

        void CopyReport()
        {
            if (analysis == null) return;
            string text = EventReport.Text(analysis, "Tweak Bench " + Release.Version + " event report (" + RangeNames[range].ToLowerInvariant() + ")", problems);
            Ui.CopyText(text);
            Ctx.SetStatus("Copied the report. Paste it into a message, a forum post or a support request.");
        }

        void OpenEventViewer()
        {
            if (Ctx.IsDemo) { Ctx.SetStatus("Demo mode: Event Viewer is not opened."); return; }
            string problem = EventLogSource.OpenWindowsEventViewer();
            Ctx.SetStatus(problem ?? "Opened Windows Event Viewer.", problem != null);
        }

        void Rebuild()
        {
            if (host == null) return;
            host.Content = allTab ? BuildAll() : BuildMatters();
        }

        // ------------------------------------------------------------------ "What matters"

        static string Kind(Importance i)
        {
            switch (i)
            {
                case Importance.Serious: return "Bad";
                case Importance.WorthALook: return "Warn";
                case Importance.ForYourInformation: return "Info";
                default: return "Muted";
            }
        }

        static FrameworkElement ImportancePill(Importance i, string text = null)
        {
            string k = Kind(i);
            return Ui.Pill(text ?? EventKnowledge.ImportanceName(i), k, k == "Muted" ? "BtnBg" : k + "Bg");
        }

        static string TopicGlyph(string topic)
        {
            switch (topic)
            {
                case EventKnowledge.TopicCrashes: return "";
                case EventKnowledge.TopicHardware: return "";
                case EventKnowledge.TopicMemory: return "";
                case EventKnowledge.TopicGraphics: return "";
                case EventKnowledge.TopicDisks: return "";
                case EventKnowledge.TopicUpdates: return "";
                case EventKnowledge.TopicApps: return "";
                case EventKnowledge.TopicServices: return "";
                case EventKnowledge.TopicNetwork: return "";
                case EventKnowledge.TopicSleep: return "";
                default: return "";
            }
        }

        FrameworkElement LoadingCard(string text)
        {
            var p = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 26, 0, 26) };
            var g = Ui.Glyph("", 28, "Muted");
            g.HorizontalAlignment = HorizontalAlignment.Center;
            p.Children.Add(g);
            var t = Ui.Text(text, "Text", true, 14);
            t.HorizontalAlignment = HorizontalAlignment.Center;
            t.Margin = new Thickness(0, 10, 0, 0);
            p.Children.Add(t);
            return Ui.Card(p);
        }

        FrameworkElement BuildMatters()
        {
            var stack = new StackPanel();
            if (analysis == null)
            {
                stack.Children.Add(LoadingCard(loading ? "Reading the event logs…" : "Press Refresh to read the event logs."));
                return stack;
            }
            foreach (string p in problems) stack.Children.Add(Ui.Note(p, "Warn"));
            stack.Children.Add(HeadlineCard());

            var main = analysis.Incidents.Where(i => i.Importance <= Importance.WorthALook).ToList();
            var smaller = analysis.Incidents.Where(i => i.Importance > Importance.WorthALook).ToList();
            if (main.Count > 0)
            {
                stack.Children.Add(Ui.Section("Needs attention", main.Count == 1 ? "One thing, explained." : main.Count + " things, most serious first."));
                foreach (var inc in main) stack.Children.Add(IncidentCard(inc, false));
            }
            if (smaller.Count > 0) stack.Children.Add(SmallerCard(smaller));
            stack.Children.Add(StartsCard());

            string rangeText = "the " + RangeNames[range].ToLowerInvariant();
            var foot = Ui.Para("Read " + analysis.EventCount.ToString("N0", CultureInfo.CurrentCulture) + " events from " + rangeText + " (" + analysis.ErrorCount.ToString("N0", CultureInfo.CurrentCulture) + " errors, "
                + analysis.WarningCount.ToString("N0", CultureInfo.CurrentCulture) + " warnings). " + analysis.HarmlessCount.ToString("N0", CultureInfo.CurrentCulture)
                + " of the errors and warnings are routine notices that Windows logs on every PC, so they are left out here. Every event is on the All events tab.", "Muted", 12);
            foot.Margin = new Thickness(2, 4, 0, 8);
            stack.Children.Add(foot);
            return stack;
        }

        FrameworkElement HeadlineCard()
        {
            string kind = analysis.HeadlineImportance == Importance.Serious ? "Bad" : analysis.HeadlineImportance == Importance.WorthALook ? "Warn" : "Good";
            string glyph = kind == "Bad" ? "" : kind == "Warn" ? "" : "";
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var icon = Ui.Glyph(glyph, 22, kind);
            icon.VerticalAlignment = VerticalAlignment.Top;
            icon.Margin = new Thickness(0, 2, 14, 0);
            grid.Children.Add(icon);
            var text = new StackPanel();
            text.Children.Add(Ui.Text("In short · " + RangeNames[range].ToLowerInvariant(), "Muted", true, 12));
            var head = Ui.Para(analysis.Headline, "Text", 15.5);
            head.FontWeight = FontWeights.SemiBold;
            head.Margin = new Thickness(0, 3, 0, 0);
            text.Children.Add(head);
            Grid.SetColumn(text, 1);
            grid.Children.Add(text);
            var b = new Border { Child = grid, CornerRadius = new CornerRadius(10), Padding = new Thickness(18, 14, 18, 14), Margin = new Thickness(0, 0, 0, 8) };
            Ui.Ref(b, Border.BackgroundProperty, kind + "Bg");
            return b;
        }

        static TextBlock Label(string text)
        {
            var t = Ui.Text(text, "Muted", true, 12);
            t.Margin = new Thickness(0, 12, 0, 3);
            return t;
        }

        FrameworkElement IncidentCard(Incident inc, bool compact)
        {
            var card = Ui.Style(new Border(), "CardBorder");
            card.Padding = new Thickness(18, 14, 18, 14);
            card.Margin = new Thickness(0, 0, 0, 10);
            var stack = new StackPanel();
            card.Child = stack;

            var top = new Grid();
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(34) });
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var glyph = Ui.Glyph(TopicGlyph(inc.Topic), 18, Kind(inc.Importance) == "Muted" ? "Muted" : Kind(inc.Importance));
            glyph.VerticalAlignment = VerticalAlignment.Top;
            glyph.Margin = new Thickness(0, 2, 0, 0);
            top.Children.Add(glyph);
            var titles = new StackPanel { Margin = new Thickness(0, 0, 12, 0) };
            var title = Ui.Para(inc.Title, "Text", compact ? 14 : 15);
            title.FontWeight = FontWeights.SemiBold;
            titles.Children.Add(title);
            string when = inc.LastTime.HasValue && inc.Count > 1 && inc.LastTime.Value.Date != inc.Time.Date
                ? EventAnalyzer.When(inc.Time) + " to " + EventAnalyzer.When(inc.LastTime.Value)
                : EventAnalyzer.When(inc.Time);
            var sub = Ui.Text(Cap(when) + " · " + inc.Topic, "Muted", false, 12);
            sub.Margin = new Thickness(0, 2, 0, 0);
            titles.Children.Add(sub);
            Grid.SetColumn(titles, 1);
            top.Children.Add(titles);
            var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Top };
            var ackButton = Ui.Button("", null, "Ghost");
            ackButton.Padding = new Thickness(9, 1, 9, 2);
            ackButton.FontSize = 11.5;
            ackButton.VerticalAlignment = VerticalAlignment.Center;
            ackButton.Margin = new Thickness(0, 0, 8, 0);
            right.Children.Add(ackButton);
            var pill = ImportancePill(inc.Importance);
            right.Children.Add(pill);
            Grid.SetColumn(right, 2);
            top.Children.Add(right);
            stack.Children.Add(top);

            var body = new StackPanel { Margin = new Thickness(34, 0, 0, 0) };
            stack.Children.Add(body);

            // Acknowledged: the card stays, shrunk to its title line, until the same problem happens again.
            Action showAck = () =>
            {
                bool ack = Acks.IsAcknowledged(inc);
                body.Visibility = ack ? Visibility.Collapsed : Visibility.Visible;
                if (ack)
                {
                    var row = new StackPanel { Orientation = Orientation.Horizontal };
                    var check = Ui.Glyph("\uE73E", 11);
                    check.Margin = new Thickness(0, 1, 6, 0);
                    row.Children.Add(check);
                    row.Children.Add(new TextBlock { Text = "Acknowledged", VerticalAlignment = VerticalAlignment.Center });
                    ackButton.Content = row;
                    ackButton.ToolTip = "You acknowledged this. Press to show the details again. It also opens again by itself if it happens again.";
                }
                else
                {
                    ackButton.Content = "Acknowledge";
                    ackButton.ToolTip = "Mark this as seen: the card stays here, shrunk to its title, until it happens again.";
                }
            };
            ackButton.Click += (sender, args) =>
            {
                if (Acks.IsAcknowledged(inc)) Acks.Unacknowledge(inc); else Acks.Acknowledge(inc);
                if (!Ctx.IsDemo)
                {
                    try { Acks.Save(); }
                    catch (Exception ex) { Ctx.SetStatus("Could not save the acknowledgement: " + ex.Message, true); }
                }
                showAck();
            };
            body.Children.Add(Label("What happened"));
            body.Children.Add(Ui.Para(inc.WhatHappened, "Text"));

            var more = new StackPanel();
            if (!string.IsNullOrEmpty(inc.LikelyCause))
            {
                more.Children.Add(Label("Likely cause"));
                more.Children.Add(Ui.Para(inc.LikelyCause, "Text"));
            }
            if (inc.Steps.Count > 0)
            {
                more.Children.Add(Label("What you can do"));
                foreach (string s in inc.Steps) more.Children.Add(Bullet(s));
            }
            if (!string.IsNullOrEmpty(inc.DumpFile) && Ctx.IsElevated && !Ctx.IsDemo)
            {
                bool exists = false;
                try { exists = File.Exists(inc.DumpFile); } catch (Exception) { }
                if (exists)
                {
                    string dump = inc.DumpFile;
                    var show = Ui.Button("Show the crash file in File Explorer", () => ShowFile(dump), "Link");
                    show.HorizontalAlignment = HorizontalAlignment.Left;
                    show.Margin = new Thickness(0, 6, 0, 0);
                    more.Children.Add(show);
                }
                else more.Children.Add(Muted("That crash file is no longer on this PC (Windows removes old ones)."));
            }

            var evidence = new StackPanel { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 8, 0, 0) };
            bool built = false;
            Button toggle = null;
            string label = inc.EventTotal > inc.Evidence.Count
                ? "Show the newest " + inc.Evidence.Count + " of the " + inc.EventTotal.ToString("N0", CultureInfo.CurrentCulture) + " events behind this"
                : "Show the " + (inc.Evidence.Count == 1 ? "event" : inc.Evidence.Count + " events") + " behind this";
            toggle = Ui.Button(label + "  ", () =>
            {
                if (!built) { foreach (var e in inc.Evidence.OrderByDescending(x => x.Time).ThenByDescending(x => x.RecordId)) evidence.Children.Add(EventRow(e)); built = true; }
                bool open = evidence.Visibility != Visibility.Visible;
                evidence.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
                toggle.Content = (open ? "Hide the events" : label) + "  " + (open ? "" : "");
            }, "Link");
            toggle.FontFamily = new FontFamily("Segoe UI, Segoe Fluent Icons, Segoe MDL2 Assets");
            toggle.HorizontalAlignment = HorizontalAlignment.Left;
            toggle.Margin = new Thickness(0, 10, 0, 0);
            if (inc.Evidence.Count > 0) { more.Children.Add(toggle); more.Children.Add(evidence); }

            if (compact)
            {
                more.Visibility = Visibility.Collapsed;
                Button details = null;
                details = Ui.Button("More about this", () =>
                {
                    bool open = more.Visibility != Visibility.Visible;
                    more.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
                    details.Content = open ? "Less" : "More about this";
                }, "Link");
                details.HorizontalAlignment = HorizontalAlignment.Left;
                details.Margin = new Thickness(0, 6, 0, 0);
                body.Children.Add(details);
            }
            body.Children.Add(more);
            showAck();
            return card;
        }

        static string Cap(string s) { return string.IsNullOrEmpty(s) ? s : char.ToUpper(s[0], CultureInfo.CurrentCulture) + s.Substring(1); }

        static FrameworkElement Bullet(string text)
        {
            var g = new Grid { Margin = new Thickness(0, 2, 0, 2) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var dot = Ui.Text("•", "Muted");
            dot.VerticalAlignment = VerticalAlignment.Top;
            g.Children.Add(dot);
            var p = Ui.Para(text, "Text");
            Grid.SetColumn(p, 1);
            g.Children.Add(p);
            return g;
        }

        static TextBlock Muted(string text)
        {
            var p = Ui.Para(text, "Muted", 12);
            p.Margin = new Thickness(0, 6, 0, 0);
            return p;
        }

        void ShowFile(string path)
        {
            try { Process.Start(new ProcessStartInfo("explorer.exe", "/select,\"" + path + "\"") { UseShellExecute = true }); }
            catch (Exception ex) { Ctx.SetStatus("File Explorer could not be opened: " + ex.Message, true); }
        }

        FrameworkElement SmallerCard(List<Incident> smaller)
        {
            var panel = new StackPanel();
            var list = new StackPanel { Visibility = smallerOpen ? Visibility.Visible : Visibility.Collapsed, Margin = new Thickness(0, 10, 0, 0) };
            bool built = false;
            Action build = () => { if (built) return; foreach (var inc in smaller) list.Children.Add(IncidentCard(inc, true)); built = true; };
            if (smallerOpen) build();
            Button toggle = null;
            Func<string> label = () => (smallerOpen ? "Hide" : "Show") + " " + (smaller.Count == 1 ? "it" : "them");
            toggle = Ui.Button(label(), () =>
            {
                smallerOpen = !smallerOpen;
                if (smallerOpen) build();
                list.Visibility = smallerOpen ? Visibility.Visible : Visibility.Collapsed;
                toggle.Content = label();
            }, "Ghost");
            var head = new Grid();
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var text = new StackPanel();
            text.Children.Add(Ui.Heading("Smaller things (" + smaller.Count + ")", "H2"));
            var sub = Ui.Para("Worth knowing, not worth worrying about: one-off app crashes, crashes while Windows was closing apps anyway, restarts Windows Update did by itself, and similar notes.");
            sub.Margin = new Thickness(0, 3, 12, 0);
            text.Children.Add(sub);
            head.Children.Add(text);
            toggle.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(toggle, 1);
            head.Children.Add(toggle);
            panel.Children.Add(head);
            panel.Children.Add(list);
            var card = Ui.Card(panel);
            card.Margin = new Thickness(0, 8, 0, 14);
            return card;
        }

        FrameworkElement StartsCard()
        {
            var panel = new StackPanel();
            panel.Children.Add(Ui.Heading("Start-ups and shutdowns", "H2"));
            var blurb = Ui.Para("Each time Windows started, and how it had stopped before. A clean restart normally takes a few minutes.");
            blurb.Margin = new Thickness(0, 3, 0, 8);
            panel.Children.Add(blurb);
            if (analysis.Starts.Count == 0) panel.Children.Add(Ui.Para("Windows did not start in this time range: it has been running the whole time.", "Text"));
            var rows = allStartsShown ? analysis.Starts : analysis.Starts.Take(StartsShown).ToList();
            foreach (var s in rows) panel.Children.Add(StartRow(s));
            if (!allStartsShown && analysis.Starts.Count > StartsShown)
            {
                var all = Ui.Button("Show all " + analysis.Starts.Count, () => { allStartsShown = true; Rebuild(); }, "Link");
                all.HorizontalAlignment = HorizontalAlignment.Left;
                all.Margin = new Thickness(0, 8, 0, 0);
                panel.Children.Add(all);
            }
            var card = Ui.Card(panel);
            card.Margin = new Thickness(0, 0, 0, 10);
            return card;
        }

        FrameworkElement StartRow(StartRecord s)
        {
            string pillText, kind;
            switch (s.How)
            {
                case "restart":
                    if (s.Incident != null) { pillText = s.Incident.Kind == "stuck-restart" ? "Stuck restart" : "Slow restart"; kind = Kind(s.Incident.Importance); }
                    else { pillText = "Restarted"; kind = "Good"; }
                    break;
                case "shutdown": pillText = "Shut down"; kind = "Good"; break;
                case "crash": pillText = "Blue screen"; kind = "Bad"; break;
                case "power-button": pillText = "Froze"; kind = "Bad"; break;
                case "freeze": pillText = "Stopped"; kind = "Bad"; break;
                default: pillText = "Unknown"; kind = "Muted"; break;
            }
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(190) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(118) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var time = Ui.Text(s.Started.ToString("ddd d MMM", CultureInfo.CurrentCulture) + ", " + s.Started.ToString("t", CultureInfo.CurrentCulture), "Text", true, 13);
            time.VerticalAlignment = VerticalAlignment.Top;
            grid.Children.Add(time);
            var pill = Ui.Pill(pillText, kind, kind == "Muted" ? "BtnBg" : kind + "Bg");
            pill.VerticalAlignment = VerticalAlignment.Top;
            pill.Margin = new Thickness(0, 1, 0, 0);
            Grid.SetColumn(pill, 1);
            grid.Children.Add(pill);
            var desc = Ui.Para("Windows started. Before that: " + LowerFirst(s.Description), "Text", 13);
            Grid.SetColumn(desc, 2);
            grid.Children.Add(desc);
            var border = new Border { Child = grid, Padding = new Thickness(2, 8, 2, 8), BorderThickness = new Thickness(0, 1, 0, 0) };
            Ui.Ref(border, Border.BorderBrushProperty, "Border");
            return border;
        }

        static string LowerFirst(string s) { return string.IsNullOrEmpty(s) || (s.Length > 1 && char.IsUpper(s[1])) ? s : char.ToLower(s[0], CultureInfo.CurrentCulture) + s.Substring(1); }

        // ------------------------------------------------------------------ one event

        FrameworkElement EventRow(LogEvent e)
        {
            var x = Explain(e);
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(26) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            string levelKind = e.IsError ? "Bad" : e.IsWarning ? "Warn" : "Muted";
            var level = Ui.Glyph(e.IsError ? "" : e.IsWarning ? "" : "", 14, levelKind);
            level.VerticalAlignment = VerticalAlignment.Top;
            level.Margin = new Thickness(0, 2, 0, 0);
            level.ToolTip = e.LevelName;
            grid.Children.Add(level);

            var main = new StackPanel { Margin = new Thickness(0, 0, 12, 0) };
            var title = Ui.Para(x.Title, "Text", 13.5);
            title.FontWeight = FontWeights.SemiBold;
            main.Children.Add(title);
            var meta = new WrapPanel { Margin = new Thickness(0, 2, 0, 0) };
            meta.Children.Add(Ui.Text(e.Time.ToString("ddd d MMM", CultureInfo.CurrentCulture) + ", " + e.Time.ToString("T", CultureInfo.CurrentCulture) + "  ·  " + e.LevelName + "  ·  " + e.Log + " log  ·  "
                + EventKnowledge.FriendlyProvider(e.Provider) + "  ·  ID " + e.Id.ToString(CultureInfo.InvariantCulture) + "  ", "Muted", false, 12));
            var details = new StackPanel { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 6, 0, 2) };
            bool built = false;
            Button toggle = null;
            toggle = Ui.Button("Details", () =>
            {
                if (!built) { BuildDetails(details, e, x); built = true; }
                bool open = details.Visibility != Visibility.Visible;
                details.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
                toggle.Content = open ? "Hide details" : "Details";
            }, "Link");
            toggle.Padding = new Thickness(0);
            toggle.FontSize = 12;
            meta.Children.Add(toggle);
            main.Children.Add(meta);
            main.Children.Add(details);
            Grid.SetColumn(main, 1);
            grid.Children.Add(main);

            FrameworkElement pill = x.Known ? ImportancePill(x.Importance) : Ui.Pill("Not explained", "Muted", "BtnBg");
            pill.VerticalAlignment = VerticalAlignment.Top;
            pill.ToolTip = x.Known ? null : "Tweak Bench has no plain-English explanation for this event yet.";
            Grid.SetColumn(pill, 2);
            grid.Children.Add(pill);

            var border = new Border { Child = grid, Padding = new Thickness(2, 9, 2, 9), BorderThickness = new Thickness(0, 1, 0, 0) };
            Ui.Ref(border, Border.BorderBrushProperty, "Border");
            return border;
        }

        void BuildDetails(StackPanel details, LogEvent e, EventExplanation x)
        {
            if (!string.IsNullOrEmpty(x.Meaning)) details.Children.Add(Ui.Para(x.Meaning, "Text", 13));
            if (!string.IsNullOrEmpty(x.Advice))
            {
                var a = Ui.Para("What to do: " + x.Advice, "Text", 13);
                a.Margin = new Thickness(0, 4, 0, 0);
                details.Children.Add(a);
            }
            var cap = Ui.Text("Windows' own description", "Muted", true, 11.5);
            cap.Margin = new Thickness(0, 8, 0, 3);
            details.Children.Add(cap);
            var box = new TextBox
            {
                Text = e.Message ?? "", IsReadOnly = true, TextWrapping = TextWrapping.Wrap, FontFamily = Ui.MonoFont, FontSize = 12, AcceptsReturn = true,
                BorderThickness = new Thickness(0), Background = Brushes.Transparent, Padding = new Thickness(10, 8, 10, 8), MaxHeight = 260,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalContentAlignment = VerticalAlignment.Top, MinHeight = 0
            };
            box.SetResourceReference(Control.ForegroundProperty, "Text");
            var frame = new Border { Child = box, CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1) };
            Ui.Ref(frame, Border.BackgroundProperty, "Input");
            Ui.Ref(frame, Border.BorderBrushProperty, "Border");
            // The text box keeps the mouse wheel only while it can scroll itself; otherwise the page scrolls.
            box.PreviewMouseWheel += (s, a) =>
            {
                bool up = a.Delta > 0;
                bool canScroll = box.ExtentHeight > box.ViewportHeight + 1 && (up ? box.VerticalOffset > 0 : box.VerticalOffset + box.ViewportHeight < box.ExtentHeight - 1);
                if (canScroll) return;
                a.Handled = true;
                frame.RaiseEvent(new System.Windows.Input.MouseWheelEventArgs(a.MouseDevice, a.Timestamp, a.Delta) { RoutedEvent = UIElement.MouseWheelEvent, Source = s });
            };
            details.Children.Add(frame);
            var copy = Ui.Button("Copy this event", () =>
            {
                Ui.CopyText(e.Time.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + "  " + e.LevelName + "  " + e.Log + " / " + e.Provider + " / ID " + e.Id
                    + Environment.NewLine + x.Title + Environment.NewLine + Environment.NewLine + e.Message);
                Ctx.SetStatus("Copied the event.");
            }, "Link");
            copy.HorizontalAlignment = HorizontalAlignment.Left;
            copy.Margin = new Thickness(0, 6, 0, 0);
            details.Children.Add(copy);
        }

        // ------------------------------------------------------------------ "All events"

        FrameworkElement BuildAll()
        {
            if (allView != null) { RefreshList(); return allView; }
            var stack = new StackPanel();
            var p = Ui.Para("Every warning and error Windows logged, newest first, each with a plain-English title. Most errors in these logs are routine; the label on the right says how much each one matters. "
                + "Press Details for the explanation and Windows' own text.", "Text");
            p.Margin = new Thickness(0, 0, 0, 10);
            stack.Children.Add(p);

            errorsBox = new CheckBox { Content = "Errors", IsChecked = true };
            warningsBox = new CheckBox { Content = "Warnings", IsChecked = true };
            infoBox = new CheckBox { Content = "Information", IsChecked = false, ToolTip = "Routine events: start-ups, updates installed, services starting. There are many." };
            harmlessBox = new CheckBox { Content = "Hide usually harmless events", IsChecked = true, ToolTip = "Leave out the routine notices Windows logs on every PC" };
            logBox = new ComboBox { Width = 150 };
            foreach (string n in new[] { "Both logs", "System log", "Application log" }) logBox.Items.Add(n);
            logBox.SelectedIndex = 0;
            searchBox = Ui.Style(new TextBox { Tag = "Search: words, app, source or ID", Width = 300, ToolTip = "Filter by words in the title or Windows' text, the source, or the event ID" }, "Search");
            System.Windows.Automation.AutomationProperties.SetName(searchBox, "Search events");
            RoutedEventHandler changed = (s, e) => { shown = PageSize; RefreshList(); };
            errorsBox.Checked += changed; errorsBox.Unchecked += changed;
            warningsBox.Checked += changed; warningsBox.Unchecked += changed;
            harmlessBox.Checked += changed; harmlessBox.Unchecked += changed;
            // While the main read runs, Loaded() starts the information read itself, so a tick now only waits for it.
            infoBox.Checked += (s, e) => { shown = PageSize; if (!loading && infoEvents == null) LoadInformation(); else RefreshList(); };
            infoBox.Unchecked += changed;
            logBox.SelectionChanged += (s, e) => { shown = PageSize; RefreshList(); };
            searchTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
            searchTimer.Tick += (s, e) => { searchTimer.Stop(); shown = PageSize; RefreshList(); };
            searchBox.TextChanged += (s, e) => { searchTimer.Stop(); searchTimer.Start(); };

            stack.Children.Add(ToolsUi.Toolbar(Ui.Text("Show", "Muted", true, 12), errorsBox, warningsBox, infoBox, logBox, harmlessBox, searchBox));
            countText = Ui.Text("", "Muted", false, 12);
            countText.Margin = new Thickness(2, 0, 0, 6);
            stack.Children.Add(countText);
            listHost = new StackPanel();
            var card = Ui.Card(listHost);
            card.Padding = new Thickness(16, 4, 16, 8);
            stack.Children.Add(card);
            moreButton = Ui.Button("Show more", () => { shown += PageSize; RefreshList(); }, "Ghost");
            moreButton.HorizontalAlignment = HorizontalAlignment.Left;
            moreButton.Margin = new Thickness(0, 10, 0, 0);
            stack.Children.Add(moreButton);
            allView = stack;
            RefreshList();
            return allView;
        }

        List<LogEvent> Filtered()
        {
            IEnumerable<LogEvent> all = keyEvents;
            if (infoBox.IsChecked == true && infoEvents != null) all = all.Concat(infoEvents);
            bool err = errorsBox.IsChecked == true, warn = warningsBox.IsChecked == true, info = infoBox.IsChecked == true, hide = harmlessBox.IsChecked == true;
            string log = logBox.SelectedIndex == 1 ? "System" : logBox.SelectedIndex == 2 ? "Application" : null;
            string q = (searchBox.Text ?? "").Trim();
            return all.GroupBy(e => e.Key).Select(g => g.First())
                .Where(e => (e.IsError && err) || (e.IsWarning && warn) || (e.IsInformation && info))
                .Where(e => log == null || e.Log == log)
                .Where(e => !hide || Explain(e).Importance != Importance.UsuallyHarmless)
                .Where(e => q.Length == 0 || Matches(e, q))
                .OrderByDescending(e => e.Time).ThenByDescending(e => e.RecordId).ToList();
        }

        bool Matches(LogEvent e, string q)
        {
            int id;
            if (int.TryParse(q, NumberStyles.Integer, CultureInfo.InvariantCulture, out id) && e.Id == id) return true;
            var c = CultureInfo.CurrentCulture.CompareInfo;
            const CompareOptions o = CompareOptions.IgnoreCase;
            return c.IndexOf(Explain(e).Title, q, o) >= 0 || c.IndexOf(e.Provider ?? "", q, o) >= 0 || c.IndexOf(e.Message ?? "", q, o) >= 0;
        }

        void RefreshList()
        {
            if (listHost == null) return;
            listHost.Children.Clear();
            if (analysis == null)
            {
                countText.Text = loading ? "Reading the event logs…" : "";
                moreButton.Visibility = Visibility.Collapsed;
                return;
            }
            var list = Filtered();
            string loadingNote = infoBox.IsChecked == true && loadingInfo ? " Reading information events…" : "";
            countText.Text = list.Count == 0 ? "No events match." + loadingNote
                : "Showing " + Math.Min(shown, list.Count).ToString("N0", CultureInfo.CurrentCulture) + " of " + list.Count.ToString("N0", CultureInfo.CurrentCulture) + " events from the " + RangeNames[range].ToLowerInvariant() + ", newest first." + loadingNote;
            foreach (var e in list.Take(shown)) listHost.Children.Add(EventRow(e));
            if (list.Count == 0)
            {
                var none = Ui.Para(harmlessBox.IsChecked == true || searchBox.Text.Length > 0 ? "Try clearing the search, or untick \"Hide usually harmless events\"." : "Nothing was logged at these levels in this time range.", "Muted");
                none.Margin = new Thickness(2, 10, 0, 6);
                listHost.Children.Add(none);
            }
            // The first row has no line above it.
            var first = listHost.Children.Count > 0 ? listHost.Children[0] as Border : null;
            if (first != null && list.Count > 0) first.BorderThickness = new Thickness(0);
            moreButton.Visibility = list.Count > shown ? Visibility.Visible : Visibility.Collapsed;
            moreButton.Content = "Show " + Math.Min(PageSize, list.Count - shown).ToString("N0", CultureInfo.CurrentCulture) + " more";
        }
    }
}
