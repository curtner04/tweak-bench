using System;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using TweakBench.Tools;

namespace TweakBench.App
{
    /// <summary>
    /// Diagnostics: "Run diagnostic" checks the graphics card, memory, processor, drives, battery, devices and stability (a few minutes,
    /// read-only apart from short load tests in this program's own memory). "Watch while you play" samples an NVIDIA card once a second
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

            runButton = Ui.IconButton("", "Run diagnostic", () => Start(false), "Primary", "Run every check");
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
            watchButton = Ui.IconButton("", "Start watching", () => Start(true), "Ghost", "Watch the graphics card while you play");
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

        void Start(bool watch)
        {
            if (running) return;
            running = true;
            watchMode = watch;
            cts = new CancellationTokenSource();
            var ct = cts.Token;
            var opts = new DiagOptions { CpuSeconds = cpuBox.IsChecked == true ? 30 : 0, MemoryMb = memBox.IsChecked == true ? 2048 : 0 };
            int seconds = WatchMinutes[Math.Max(0, watchBox.SelectedIndex)] * 60;
            bar.IsIndeterminate = false;
            bar.Value = 0;
            progressText.Text = watch ? "Watching the graphics card. Start your game or benchmark now." : "Starting…";
            UpdateButtons();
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
                report = result;
                progressText.Text = (result.Cancelled ? "Stopped early. " : "") + "Finished " + result.Started.ToString("t") + ", took " + EventAnalyzer.Duration(result.Took) + ".";
                UpdateButtons();
                Render();
            }, ex =>
            {
                running = false;
                progressText.Text = "";
                UpdateButtons();
                Ctx.SetStatus("The diagnostic failed: " + ex.Message, true);
            });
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

        static string PillText(CheckStatus s)
        {
            switch (s)
            {
                case CheckStatus.Problem: return "Problem";
                case CheckStatus.Warning: return "Worth a look";
                case CheckStatus.Good: return "OK";
                case CheckStatus.Info: return "Info";
                default: return "Skipped";
            }
        }

        /// <summary>Shows a finished report (also used by the screenshot renderer with a sample report).</summary>
        public void Show(DiagReport r) { report = r; if (results != null) Render(); }

        void Render()
        {
            results.Children.Clear();
            if (report == null)
            {
                results.Children.Add(Ui.Note(Ctx.IsDemo ? "The diagnostic does not run in the demo." : "No diagnostic has run yet. Close games and heavy programs for the most useful result.", "Info"));
                return;
            }
            RenderChecks(results, report);
        }

        /// <summary>Shows a report's headline and its checks grouped by area (also used by the Network health page).</summary>
        internal static void RenderChecks(StackPanel results, DiagReport report)
        {
            int bad = report.Count(CheckStatus.Problem), warn = report.Count(CheckStatus.Warning);
            results.Children.Add(Ui.Note(report.Headline, bad > 0 ? "Bad" : warn > 0 ? "Warn" : "Good"));
            foreach (var area in report.Checks.GroupBy(c => c.Area))
            {
                var section = Ui.Section(area.Key);
                section.Margin = new Thickness(0, 14, 0, 4);
                results.Children.Add(section);
                foreach (var c in area)
                {
                    var stack = new StackPanel();
                    var head = new DockPanel { LastChildFill = true };
                    string k = Kind(c.Status);
                    var pill = Ui.Pill(PillText(c.Status), k, k == "Muted" ? "BtnBg" : k + "Bg");
                    pill.Margin = new Thickness(0, 0, 10, 0);
                    pill.VerticalAlignment = VerticalAlignment.Center;
                    head.Children.Add(pill);
                    head.Children.Add(Ui.Text(c.Name, "Text", true, 13, true));
                    stack.Children.Add(head);
                    if (c.Summary.Length > 0) { var s = Ui.Para(c.Summary, "Text", 13); s.Margin = new Thickness(0, 6, 0, 0); stack.Children.Add(s); }
                    foreach (string d in c.Details) { var t = Ui.Para(d, "Muted", 12); t.Margin = new Thickness(0, 3, 0, 0); stack.Children.Add(t); }
                    foreach (string a in c.Advice) { var t = Ui.Para("→ " + a, "Text", 12); t.Margin = new Thickness(0, 5, 0, 0); stack.Children.Add(t); }
                    var card = Ui.Card(stack);
                    card.Margin = new Thickness(0, 4, 0, 4);
                    results.Children.Add(card);
                }
            }
        }
    }
}
