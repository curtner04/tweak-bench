using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using TweakBench.Core;
using TweakBench.Tools;

namespace TweakBench.App
{
    /// <summary>
    /// Diagnostics: "Run diagnostic" checks the graphics card, memory, processor, drives, battery, devices and stability (a few minutes,
    /// read-only apart from short load tests in this program's own memory). Each finding lists what it could be: Tweak Bench rules out what it
    /// can measure, the person ticks the rest, and "Run this test again" repeats only that part. "Watch while you play" samples an NVIDIA card once a second
    /// while a game or benchmark runs, which is where a failing card shows itself.
    /// </summary>
    public sealed class DiagnosticsPage : PageBase
    {
        static readonly int[] WatchMinutes = { 2, 5, 10, 20 };

        DiagReport report;
        bool running, watchMode;
        CancellationTokenSource cts;

        Button runButton, watchButton, stopButton, copyButton, memDiagButton;
        CheckBox cpuBox, memBox;
        ComboBox watchBox;
        ProgressBar bar;
        TextBlock progressText;
        readonly StackPanel results = new StackPanel();
        DiagNotes notes;
        /// <summary>The card of each check, to jump to it from the list at the top.</summary>
        readonly Dictionary<DiagCheck, FrameworkElement> cards = new Dictionary<DiagCheck, FrameworkElement>();
        /// <summary>What the buttons on a card said last, by check id: shown on the card until the next run.</summary>
        readonly Dictionary<string, string> messages = new Dictionary<string, string>();
        List<DriverOffer> offers;

        public DiagnosticsPage(UiContext ctx) : base(ctx) { }

        public override string Id { get { return "diagnostics"; } }
        public override string Title { get { return "Diagnostics"; } }
        public override string Subtitle { get { return "Test this PC's graphics card, memory, processor, drives and battery, and explain what is wrong."; } }
        public override string Glyph { get { return ""; } }

        protected override FrameworkElement Build()
        {
            var root = new StackPanel();
            var intro = Ui.Para("Run diagnostic takes about a minute. It reads Windows' own health information and logs, then puts the processor and part of the memory under a short load and checks every answer. It changes nothing on the PC.", "Muted", 13);
            intro.Margin = new Thickness(0, 0, 0, 10);
            root.Children.Add(intro);

            runButton = Ui.IconButton("", "Run diagnostic", () => Start(false, DiagPart.All), "Primary", "Run every check");
            cpuBox = new CheckBox { Content = "Processor load test (30 s)", IsChecked = true };
            memBox = new CheckBox { Content = "Memory test (up to 2 GB)", IsChecked = true };
            stopButton = Ui.IconButton("", "Stop", Stop, "Ghost", "Stop the running test");
            copyButton = Ui.IconButton("", "Copy report", Copy, "Ghost", "Copy the results as text, to paste into a message or a repair request");
            root.Children.Add(ToolsUi.Toolbar(runButton, cpuBox, memBox, stopButton, copyButton));

            var watchHead = Ui.Text("Watch while you play", "Text", true, 14);
            var watchText = Ui.Para("A failing graphics card often looks fine when idle. Start this, then play a demanding game or run a 3D benchmark: Tweak Bench reads the card's temperature, clocks, slowdowns and connection every second and notes driver resets. NVIDIA cards only.", "Muted", 12);
            watchBox = new ComboBox { Width = 120, ToolTip = "How long to watch" };
            foreach (int m in WatchMinutes) watchBox.Items.Add(m + " minutes");
            watchBox.SelectedIndex = 1;
            watchButton = Ui.IconButton("", "Start watching", () => Start(true, DiagPart.All), "Ghost", "Watch the graphics card while you play");
            memDiagButton = Ui.IconButton("", "Windows Memory Diagnostic", OpenMemoryDiagnostic, "Ghost", "Full memory test; Windows asks before it restarts the PC");
            var watchCard = Ui.Card(Ui.Stack(6, watchHead, watchText, Ui.Row(12, watchBox, watchButton, memDiagButton)));
            watchCard.Margin = new Thickness(0, 0, 0, 14);
            root.Children.Add(watchCard);

            bar = new ProgressBar { Height = 4, Minimum = 0, Maximum = 100, Visibility = Visibility.Collapsed, Margin = new Thickness(0, 0, 0, 6) };
            progressText = Ui.Text("", "Muted", false, 12);
            progressText.Margin = new Thickness(0, 0, 0, 10);
            root.Children.Add(bar);
            root.Children.Add(progressText);
            root.Children.Add(results);
            UpdateButtons();
            Render();
            return root;
        }

        void UpdateButtons()
        {
            runButton.IsEnabled = watchButton.IsEnabled = !running && !Ctx.IsDemo;
            cpuBox.IsEnabled = memBox.IsEnabled = watchBox.IsEnabled = !running;
            stopButton.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
            copyButton.IsEnabled = report != null && !running;
            bar.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
        }

        /// <summary>Runs the whole diagnostic, or only <paramref name="parts"/> and puts the new results into the report on screen.</summary>
        void Start(bool watch, DiagPart parts)
        {
            if (running || Ctx.IsDemo) return;
            bool again = parts != DiagPart.All && report != null && report.IsPc;
            running = true;
            cts = new CancellationTokenSource();
            var ct = cts.Token;
            // Testing one part again always runs it, whatever the boxes at the top say.
            var opts = new DiagOptions { Parts = parts, CpuSeconds = again || cpuBox.IsChecked == true ? 30 : 0, MemoryMb = again || memBox.IsChecked == true ? 2048 : 0 };
            int seconds = WatchMinutes[Math.Max(0, watchBox.SelectedIndex)] * 60;
            bar.IsIndeterminate = false;
            bar.Value = 0;
            progressText.Text = watch ? "Watching the graphics card. Start your game or benchmark now." : "Starting…";
            UpdateButtons();
            Render();
            if (again) bar.BringIntoView();
            Action<string, int> progress = (s, p) => Ctx.OnUi(() =>
            {
                if (!running) return;
                progressText.Text = s;
                if (p >= 0) bar.Value = p;
            });
            DiagReport result = null;
            Ctx.RunInBackground(watch ? "Watching the graphics card" : "Running the diagnostic", () =>
            {
                result = watch ? Diagnostics.WatchGpu(seconds, ct, progress) : Diagnostics.Run(opts, progress, ct);
            }, () =>
            {
                running = false;
                string finished = (result.Cancelled ? "Stopped early. " : "") + (again ? "Tested again at " : "Finished ") + result.Started.ToString("t") + ", took " + EventAnalyzer.Duration(result.Took) + ".";
                progressText.Text = finished;
                // A stopped repeat has nothing new to say: the earlier result stays.
                if (!again) { report = result; watchMode = watch; messages.Clear(); offers = null; }
                else if (!result.Cancelled)
                {
                    foreach (var c in result.Checks) messages.Remove(c.Id);
                    report.Merge(result, parts);
                }
                UpdateButtons();
                Judge(true);
                Render();
                if (again && !result.Cancelled)
                {
                    var first = report.Checks.FirstOrDefault(c => c.Retested == result.Started && c.Matters) ?? report.Checks.FirstOrDefault(c => c.Retested == result.Started);
                    if (first != null) Jump(first);
                }
            }, ex =>
            {
                running = false;
                progressText.Text = "";
                UpdateButtons();
                Render();
                Ctx.SetStatus("The diagnostic failed: " + ex.Message, true);
            });
        }

        /// <summary>Works out the causes again with what the person ticked. After a run, a check that came back good forgets its ticks.</summary>
        void Judge(bool afterRun)
        {
            if (report == null || !report.IsPc || report.Context == null) return;
            if (notes == null) notes = Ctx.IsDemo ? DiagNotes.Load(Path.Combine(Path.GetTempPath(), "no-diagnostics-in-demo.json")) : DiagNotes.Load();
            if (afterRun)
            {
                bool forgot = false;
                foreach (var c in report.Checks.Where(c => c.Status == CheckStatus.Good && c.Id.Length > 0)) forgot |= notes.Forget(c.Id);
                if (forgot) SaveNotes();
            }
            DiagCauses.Apply(report, report.Context, notes, DateTime.Now);
        }

        void SaveNotes()
        {
            if (Ctx.IsDemo) return;
            try { notes.Save(); } catch (Exception ex) { Ctx.SetStatus("Your answer could not be saved: " + ex.Message, true); }
        }

        void Jump(DiagCheck c)
        {
            FrameworkElement card;
            if (cards.TryGetValue(c, out card)) Ctx.Dispatcher.BeginInvoke(new Action(() => card.BringIntoView()), System.Windows.Threading.DispatcherPriority.Background);
        }

        void Stop() { if (cts != null) cts.Cancel(); progressText.Text = "Stopping…"; }

        void Copy()
        {
            if (report == null) return;
            Ui.CopyText(report.Text("Tweak Bench " + Release.Version + (watchMode ? " graphics card watch" : " diagnostic")));
            Ctx.SetStatus("The report was copied.", false);
        }

        static void OpenMemoryDiagnostic()
        {
            try { Process.Start(new ProcessStartInfo("mdsched.exe") { UseShellExecute = true })?.Dispose(); }
            catch (Exception) { }
        }

        static string Kind(CheckStatus s)
        {
            switch (s)
            {
                case CheckStatus.Problem: return "Bad";
                case CheckStatus.Warning: return "Warn";
                case CheckStatus.Good: return "Good";
                case CheckStatus.Info: return "Info";
                default: return "Muted";
            }
        }

        /// <summary>Shows a finished report (also used by the screenshot renderer with a sample report).</summary>
        public void Show(DiagReport r) { report = r; Judge(false); if (results != null) Render(); }

        void Render()
        {
            results.Children.Clear();
            if (report == null)
            {
                results.Children.Add(Ui.Note(Ctx.IsDemo ? "The diagnostic does not run in the demo." : "No diagnostic has run yet. Close games and heavy programs for the most useful result.", "Info"));
                return;
            }
            cards.Clear();
            RenderChecks(results, report, this);
        }

        /// <summary>The findings that need attention, each a link to its card: this run's tests first, then Windows' older records.</summary>
        FrameworkElement Summary()
        {
            var list = report.Findings;
            if (!report.IsPc || list.Count == 0) return null;
            var stack = new StackPanel();
            foreach (var group in list.GroupBy(c => c.FromLogs))
            {
                var title = Ui.Text(group.Key ? "From Windows' records, before or during this run" : "Found by this run's tests", "Muted", true, 12);
                title.Margin = new Thickness(0, stack.Children.Count == 0 ? 0 : 10, 0, 2);
                stack.Children.Add(title);
                foreach (var c in group)
                {
                    var check = c;
                    var row = new DockPanel { LastChildFill = true, Margin = new Thickness(0, 4, 0, 0) };
                    string k = Kind(c.Status);
                    var pill = Ui.Pill(Diagnostics.PillWord(c.Status), k, k + "Bg");
                    pill.VerticalAlignment = VerticalAlignment.Top;
                    pill.Margin = new Thickness(0, 1, 10, 0);
                    row.Children.Add(pill);
                    var show = Ui.Button("Show", () => Jump(check), "Link", "Go to " + c.Name);
                    show.VerticalAlignment = VerticalAlignment.Top;
                    show.Margin = new Thickness(10, 0, 0, 0);
                    DockPanel.SetDock(show, Dock.Right);
                    row.Children.Add(show);
                    row.Children.Add(Ui.Para(c.Area + ": " + (c.Summary.Length > 0 ? c.Summary : c.Name), "Text", 13));
                    stack.Children.Add(row);
                }
            }
            var card = Ui.Card(stack);
            card.Margin = new Thickness(0, 4, 0, 4);
            return card;
        }

        /// <summary>Under a finding: what it could be with a tick for each, the buttons that help, and "Run this test again".</summary>
        FrameworkElement Extras(DiagCheck c)
        {
            if (!report.IsPc) return null;
            var stack = new StackPanel();
            if (c.Causes.Count > 0)
            {
                var head = Ui.Text("What it could be", "Text", true, 12);
                head.Margin = new Thickness(0, 12, 0, 0);
                stack.Children.Add(head);
                stack.Children.Add(Ui.Para("Tick what you have checked and ruled out. Tweak Bench remembers it for the next run.", "Muted", 12));
                foreach (var k in c.Causes) stack.Children.Add(CauseRow(c, k));
                string left = DiagCauses.Left(c);
                if (left.Length > 0) stack.Children.Add(Ui.Note(left, "Info"));
            }
            string message;
            if (messages.TryGetValue(c.Id, out message)) stack.Children.Add(Ui.Note(message, "Info"));
            if (c.HardwareIds.Count > 0 && offers != null) foreach (var o in DriverFinder.For(offers, c.HardwareIds)) stack.Children.Add(OfferRow(c, o));

            var buttons = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
            // Logs only change when something happens again, so those get "I know what this was" instead of a repeat.
            bool found = c.Status == CheckStatus.Problem || c.Status == CheckStatus.Warning || c.Status == CheckStatus.Skipped || c.Id == "devices" && c.Status == CheckStatus.Info;
            if (found && !c.FromLogs && c.Part != DiagPart.None) AddButton(buttons, "Run this test again", () => Start(false, c.Part), "Repeats only this part and compares it with the result above");
            if (c.Id == "cpu.slowed" && found) AddButton(buttons, "Test the processor now", () => Start(false, DiagPart.Processor), "Runs the load test and checks whether it is held back today");
            if (c.FromLogs && c.LastSeen.HasValue && (c.Matters || c.Explained))
                AddButton(buttons, c.Explained ? "Count it again" : "I know what this was", () => { notes.SetExplained(c.Id, c.Explained ? (DateTime?)null : c.LastSeen); SaveNotes(); Judge(false); Render(); Jump(c); },
                    c.Explained ? "Treat it as a finding again" : "Stops counting it. If it happens again after this, it comes back.");
            foreach (var a in c.Actions) { var act = a; AddButton(buttons, a.Label, () => Do(c, act), a.Tip); }
            if (buttons.Children.Count > 0) stack.Children.Add(buttons);
            return stack.Children.Count == 0 ? null : stack;
        }

        void AddButton(Panel panel, string label, Action click, string tip)
        {
            var b = Ui.Button(label, click, "Small", string.IsNullOrEmpty(tip) ? null : tip);
            b.Margin = new Thickness(0, 0, 8, 6);
            b.IsEnabled = !running;    // in the demo Do and Start refuse
            panel.Children.Add(b);
        }

        FrameworkElement CauseRow(DiagCheck c, DiagCause k)
        {
            var text = new StackPanel();
            var title = Ui.Para(k.Text, k.Open ? "Text" : "Muted", 13);
            if (k.Likely && k.Open)
            {
                var line = new WrapPanel();
                title.Margin = new Thickness(0, 0, 8, 0);
                line.Children.Add(title);
                line.Children.Add(Ui.Pill("Most likely", "Warn", "WarnBg", 10));
                text.Children.Add(line);
            }
            else text.Children.Add(title);
            string status = k.Measured ? "Ruled out by this run. " : k.RuledOutAt.HasValue ? "You ruled this out on " + k.RuledOutAt.Value.ToString("d MMM") + ". " : "";
            string detail = (status + k.Evidence + (k.Open && k.How.Length > 0 ? (k.Evidence.Length > 0 ? " " : "") + k.How : "")).Trim();
            if (detail.Length > 0) text.Children.Add(Ui.Para(detail, "Muted", 12));
            if (k.Measured)
            {
                // Settled by the test: a tick to read, not a box to press.
                var done = new DockPanel { Margin = new Thickness(7, 8, 0, 0), LastChildFill = true };
                var tick = Ui.Glyph("\uE73E", 14, "Good");
                tick.VerticalAlignment = VerticalAlignment.Top;
                tick.Margin = new Thickness(2, 2, 10, 0);
                done.Children.Add(tick);
                done.Children.Add(text);
                return done;
            }
            // The wrapping check box style: hints are full sentences.
            var box = Ui.Style(new CheckBox { Content = text, IsChecked = !k.Open }, "AppChoice");
            System.Windows.Automation.AutomationProperties.SetName(box, "Ruled out: " + k.Text);
            box.Click += (s, e) => { notes.SetRuledOut(c.Id, k.Id, box.IsChecked == true, DateTime.Now); SaveNotes(); Judge(false); Render(); Jump(c); };
            var row = new StackPanel { Margin = new Thickness(0, 4, 0, 0) };
            row.Children.Add(box);
            if (k.Open && k.Actions.Count > 0)
            {
                var buttons = new WrapPanel { Margin = new Thickness(33, 2, 0, 0) };
                foreach (var a in k.Actions) { var act = a; AddButton(buttons, a.Label, () => Do(c, act), a.Tip); }
                row.Children.Add(buttons);
            }
            return row;
        }

        FrameworkElement OfferRow(DiagCheck c, DriverOffer o)
        {
            var row = new DockPanel { Margin = new Thickness(0, 6, 0, 0), LastChildFill = true };
            var b = Ui.Button("Install", () => Install(c, o), "Small", "Windows Update downloads and installs it. Windows asks for administrator approval.");
            b.IsEnabled = !running;
            DockPanel.SetDock(b, Dock.Right);
            row.Children.Add(b);
            row.Children.Add(Ui.Para(o.Title + (o.Date.Length > 0 ? " (" + o.Date + ")" : ""), "Text", 12));
            return row;
        }

        void Say(DiagCheck c, string text) { messages[c.Id] = text; Render(); Jump(c); }

        void Do(DiagCheck c, DiagAction a)
        {
            string t = a.Target;
            try
            {
                if (t.StartsWith("page:", StringComparison.Ordinal)) { Ctx.Navigate(t.Substring(5)); return; }
                if (Ctx.IsDemo) return;
                if (t.StartsWith("retest:", StringComparison.Ordinal)) { Start(false, (DiagPart)int.Parse(t.Substring(7))); return; }
                if (t == "memdiag") { OpenMemoryDiagnostic(); return; }
                if (t == "drivers") { FindDrivers(c); return; }
                if (t == "powermode") { SwitchPowerMode(c); return; }
                string open = t == "devmgmt" ? "devmgmt.msc" : t.StartsWith("open:", StringComparison.Ordinal) ? t.Substring(5) : t.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ? t : null;
                if (open != null) Process.Start(new ProcessStartInfo(open) { UseShellExecute = true })?.Dispose();
            }
            catch (Exception ex) { Ctx.SetStatus("Could not open it: " + ex.Message, true); }
        }

        void SwitchPowerMode(DiagCheck c)
        {
            var now = PowerState.Read(false);
            string error = PowerMode.Set(PowerMode.BestPerformance, now.PluggedIn != false);
            if (error != null) { Say(c, "The power mode was not changed. " + error); return; }
            if (now.Mode.HasValue && !notes.PowerModeBefore.HasValue) { notes.PowerModeBefore = now.Mode; SaveNotes(); }
            report.Context.Power.Mode = PowerMode.BestPerformance;
            Say(c, "The power mode is now Best performance. Run the test again to see whether it helped. \"Put the power mode back\" is at the top of this page.");
        }

        void RestorePowerMode()
        {
            if (notes == null) notes = DiagNotes.Load();
            var before = Ctx.IsDemo ? null : notes.PowerModeBefore;
            if (!before.HasValue) return;
            string error = PowerMode.Set(before.Value, PowerState.Read(false).PluggedIn != false);
            if (error == null) { notes.PowerModeBefore = null; SaveNotes(); }
            if (error == null && report != null && report.Context != null) report.Context.Power.Mode = before;
            Ctx.SetStatus(error ?? "The power mode is " + PowerMode.Name(before.Value) + " again.", error != null);
            Judge(false);
            Render();
        }

        void FindDrivers(DiagCheck c)
        {
            List<DriverOffer> found = null;
            Say(c, "Asking Windows Update. This can take a minute or two…");
            Ctx.RunInBackground("Looking for a driver", () => { found = DriverFinder.Search(); }, () =>
            {
                offers = found;
                int hits = DriverFinder.For(found, c.HardwareIds).Count;
                Say(c, hits > 0 ? "Windows Update has " + (hits == 1 ? "a driver" : hits + " drivers") + " for this device:"
                    : "Windows Update has no driver for this device" + (found.Count > 0 ? " (it offers " + Cmd.Plural(found.Count, "driver", "drivers") + " for other devices, under Settings > Windows Update > Advanced options > Optional updates)" : "") + ". Get it from the maker instead.");
            }, ex => Say(c, ex.Message));
        }

        void Install(DiagCheck c, DriverOffer o)
        {
            if (!Ui.Confirm(Ctx.Window, "Install this driver through Windows Update?\n\n" + o.Title + "\n\nWindows asks for administrator approval. If it causes trouble, Device Manager can roll it back.")) return;
            bool ok = false;
            string message = "";
            Say(c, "Installing the driver…");
            Ctx.RunInBackground("Installing a driver", () => { message = DriverFinder.Install(o, out ok); }, () =>
            {
                if (ok) offers = null;
                Say(c, message + (ok ? " Run this test again to check the device." : ""));
            }, ex => Say(c, "The driver could not be installed: " + ex.Message));
        }

        /// <summary>Shows a report's headline and its checks grouped by area (also used by the Network health page, without a page to act on).</summary>
        internal static void RenderChecks(StackPanel results, DiagReport report, DiagnosticsPage page = null)
        {
            int bad = report.Count(CheckStatus.Problem), warn = report.Count(CheckStatus.Warning);
            results.Children.Add(Ui.Note(report.Headline, bad > 0 ? "Bad" : warn > 0 ? "Warn" : "Good"));
            if (page != null)
            {
                var before = page.notes == null ? null : page.notes.PowerModeBefore;
                if (before.HasValue)
                {
                    var row = new WrapPanel { Margin = new Thickness(0, 2, 0, 4) };
                    page.AddButton(row, "Put the power mode back to " + PowerMode.Name(before.Value), () => page.RestorePowerMode(), "You switched it to Best performance from this page");
                    results.Children.Add(row);
                }
                var summary = page.Summary();
                if (summary != null) results.Children.Add(summary);
            }
            foreach (var area in report.Checks.GroupBy(c => c.Area))
            {
                var section = Ui.Section(area.Key);
                section.Margin = new Thickness(0, 14, 0, 4);
                results.Children.Add(section);
                foreach (var c in area)
                {
                    var stack = new StackPanel();
                    var head = new DockPanel { LastChildFill = true };
                    string k = c.Explained ? "Muted" : Kind(c.Status);
                    var pill = Ui.Pill(c.Explained ? "Explained" : Diagnostics.PillWord(c.Status), k, k == "Muted" ? "BtnBg" : k + "Bg");
                    pill.Margin = new Thickness(0, 0, 10, 0);
                    pill.VerticalAlignment = VerticalAlignment.Center;
                    head.Children.Add(pill);
                    head.Children.Add(Ui.Text(c.Name, "Text", true, 13, true));
                    stack.Children.Add(head);
                    if (c.Summary.Length > 0) { var s = Ui.Para(c.Summary, "Text", 13); s.Margin = new Thickness(0, 6, 0, 0); stack.Children.Add(s); }
                    string when = page == null || !(c.Matters || c.Explained || c.Retested.HasValue) ? "" : c.When(report.Started);
                    if (when.Length > 0) { var w = Ui.Para(when, c.FromLogs ? "Muted" : "AccentText", 12); w.Margin = new Thickness(0, 3, 0, 0); stack.Children.Add(w); }
                    foreach (string d in c.Details) { var t = Ui.Para(d, "Muted", 12); t.Margin = new Thickness(0, 3, 0, 0); stack.Children.Add(t); }
                    foreach (string a in c.Advice) { var t = Ui.Para("→ " + a, "Text", 12); t.Margin = new Thickness(0, 5, 0, 0); stack.Children.Add(t); }
                    if (page != null) { var extras = page.Extras(c); if (extras != null) stack.Children.Add(extras); }
                    var card = Ui.Card(stack);
                    card.Margin = new Thickness(0, 4, 0, 4);
                    if (page != null) page.cards[c] = card;
                    results.Children.Add(card);
                }
            }
        }
    }
}
