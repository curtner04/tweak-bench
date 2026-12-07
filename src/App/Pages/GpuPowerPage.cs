using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using TweakBench.Core;
using TweakBench.Tools;

namespace TweakBench.App
{
    /// <summary>
    /// GPU power limit: caps the most power each NVIDIA card may draw (nvidia-smi -pl), per card or all at once, with reset to default,
    /// live draw every 2 seconds while the page is open, and an optional startup task that sets the limits again after a restart.
    /// </summary>
    public sealed class GpuPowerPage : PageBase
    {
        static readonly int[] Percents = { 100, 90, 85, 80, 75, 70, 65, 60, 55, 50 };

        GpuPowerState state;
        bool reading, working;
        readonly DispatcherTimer timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };

        readonly StackPanel cardsPanel = new StackPanel();
        readonly StackPanel messages = new StackPanel();
        StackPanel allPanel;
        TextBlock totals, allPreview, startupText;
        ComboBox percentBox;
        Button applyAll, resetAll;
        CheckBox keepBox;
        Border adminNote;
        bool suppressKeep;

        sealed class CardUi
        {
            public GpuPowerInfo Info;
            public TextBlock Now, Limits, Range;
            public Border Pill;
            public Slider Slider;
            public TextBox Box;
            public Button Apply, Reset;
            public bool Edited;
        }
        readonly Dictionary<string, CardUi> cardUis = new Dictionary<string, CardUi>(StringComparer.OrdinalIgnoreCase);

        public GpuPowerPage(UiContext ctx) : base(ctx) { timer.Tick += (s, e) => Tick(); }

        public override string Id { get { return "gpu-power"; } }
        public override string Title { get { return "GPU power limit"; } }
        public override string Subtitle { get { return "Cap how much power each graphics card may draw, for a UPS, a power supply or a quieter PC."; } }
        public override string Glyph { get { return ""; } }

        bool CanChange { get { return !Ctx.IsDemo && Ctx.IsElevated && !working && state != null && state.Smi != null && state.Error == null; } }

        protected override FrameworkElement Build()
        {
            var root = new StackPanel();
            root.Children.Add(ToolsUi.Intro("A power limit is the most a graphics card may draw. Lower it when a heavy job (an AI model, rendering, a long benchmark) overloads a UPS or a power supply, or makes the PC hot and loud. The card then runs a little slower under full load; nothing else changes. Works with NVIDIA cards, through nvidia-smi, which comes with the NVIDIA driver."));

            adminNote = new Border();
            var adminButton = Ui.IconButton("", "Run as administrator", () => Ctx.RunAsAdmin(), "Ghost", "Reopen Tweak Bench with administrator rights");
            var adminInner = Ui.Stack(8, Ui.Note("Changing a power limit needs administrator rights. You can see the numbers now; reopen Tweak Bench as administrator to change them.", "Warn"), adminButton);
            adminNote.Child = adminInner;
            root.Children.Add(adminNote);

            // All cards at once.
            totals = Ui.Text("", "Text", true, 14, true);
            percentBox = new ComboBox { Width = 190, ToolTip = "Each card's limit as a share of its default limit. A card never goes below the lowest limit NVIDIA allows for it." };
            foreach (int p in Percents) percentBox.Items.Add(p == 100 ? "100% (default)" : p + "% of default");
            percentBox.SelectedIndex = 4;
            percentBox.SelectionChanged += (s, e) => UpdatePreview();
            applyAll = Ui.IconButton("", "Apply to all cards", ApplyAll, "Primary", "Set every NVIDIA card's limit to the chosen share of its default");
            resetAll = Ui.IconButton("", "Reset all to default", ResetAll, "Ghost", "Put every card back to its default limit");
            allPreview = Ui.Para("", "Muted", 12);
            keepBox = new CheckBox { Content = "Set these limits again every time Windows starts", ToolTip = "The NVIDIA driver forgets a limit when Windows restarts. This adds a Task Scheduler task (\\Tweak Bench\\GPU power limits) that runs nvidia-smi as SYSTEM after start-up and after every sign-in." };
            keepBox.Checked += (s, e) => KeepChanged(true);
            keepBox.Unchecked += (s, e) => KeepChanged(false);
            startupText = Ui.Para("", "Muted", 12);
            var refresh = Ui.IconButton("", "Refresh", () => Refresh(), "Ghost", "Read the cards again");
            var copy = Ui.IconButton("", "Copy", Copy, "Ghost", "Copy the numbers as text");
            allPanel = Ui.Stack(8, totals, Ui.Row(10, percentBox, applyAll, resetAll, refresh, copy), allPreview, keepBox, startupText);
            var allCard = ToolsUi.GroupCard("All NVIDIA cards", null, new UIElement[] { allPanel });
            root.Children.Add(allCard);

            root.Children.Add(messages);
            root.Children.Add(cardsPanel);

            var foot = Ui.Para("Good to know: the limit caps the card's average power. Very short spikes (a few thousandths of a second) can still go above it, which most UPS units ride out. The PC's processor and other parts draw power too, so leave some headroom. A limit lasts until Windows restarts or the NVIDIA driver is reinstalled, unless \"Set these limits again\" is on. Tweak Bench never overclocks: it only offers limits inside the range the driver allows.", "Muted", 12);
            foot.Margin = new Thickness(0, 6, 0, 0);
            root.Children.Add(foot);

            if (Ctx.IsDemo) { state = GpuPower.Demo(); suppressKeep = true; keepBox.IsChecked = true; suppressKeep = false; Render(); }
            else Refresh();
            return root;
        }

        public override void Shown()
        {
            if (Ctx.IsDemo) return;
            if (state != null) Refresh();
            timer.Start();
        }

        void Tick()
        {
            // Pages have no "hidden" call: stop polling once the page is off screen.
            var root = Root;
            if (root == null || !root.IsVisible || !Ctx.Window.IsVisible) { timer.Stop(); return; }
            if (Ctx.Window.WindowState == WindowState.Minimized) return;
            Refresh(true);
        }

        void Refresh(bool quiet = false)
        {
            if (reading || Ctx.IsDemo) return;
            reading = true;
            string smi = GpuPower.FindSmi();
            var others = state == null ? null : state.Others; // WMI once; the adapters do not change while the page is open
            GpuPowerState result = null;
            Action work = () => result = GpuPower.Read(Ctx.System, smi, others);
            Action done = () =>
            {
                reading = false;
                if (result == null) return;
                bool first = state == null;
                state = result;
                if (first)
                {
                    suppressKeep = true;
                    keepBox.IsChecked = Ctx.Settings.GpuPowerAtStartup || state.Startup.Count > 0;
                    suppressKeep = false;
                }
                Render();
            };
            if (quiet)
            {
                // The 2-second poll is not "busy" work: Restart need not wait for it.
                System.Threading.Tasks.Task.Run(() => { try { work(); } catch (Exception) { } Ctx.OnUi(done); });
            }
            else Ctx.RunInBackground("Reading the graphics cards", work, done, ex => { reading = false; Ctx.SetStatus("Reading the graphics cards failed: " + ex.Message, true); });
        }

        // ------------------------------------------------------------------ drawing

        void Render()
        {
            if (state == null) return;
            adminNote.Visibility = !Ctx.IsDemo && !Ctx.IsElevated && state.Cards.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

            messages.Children.Clear();
            if (state.Smi == null)
                messages.Children.Add(Ui.Note("No NVIDIA driver tools were found (nvidia-smi.exe), so there is no card here whose power Tweak Bench can limit." + OthersText(), "Info"));
            else if (state.Error != null)
                messages.Children.Add(Ui.Note("nvidia-smi did not work: " + state.Error, "Bad"));
            else if (state.Cards.Count == 0)
                messages.Children.Add(Ui.Note("nvidia-smi found no NVIDIA card." + OthersText(), "Info"));

            var limitable = state.Cards.Where(c => c.CanLimit).ToList();
            if (state.Cards.Count > 0)
            {
                string t = state.Cards.Count == 1
                    ? "Drawing " + GpuPower.W(state.TotalDraw) + " now, limit " + GpuPower.W(state.TotalLimit)
                    : "Together: drawing " + GpuPower.W(state.TotalDraw) + " now, limits add up to " + GpuPower.W(state.TotalLimit);
                if (state.TotalDefault > state.TotalLimit + 0.5) t += " (" + GpuPower.W(state.TotalDefault - state.TotalLimit) + " below the defaults)";
                totals.Text = t + ".";
            }
            else totals.Text = "No NVIDIA card to limit.";
            allPanel.IsEnabled = true;
            applyAll.IsEnabled = resetAll.IsEnabled = CanChange && limitable.Count > 0;
            keepBox.IsEnabled = CanChange && limitable.Count > 0;
            percentBox.IsEnabled = limitable.Count > 0;
            UpdatePreview();
            startupText.Text = StartupLine();

            // Per-card controls are built once per set of cards, then only their numbers change (so a slider being dragged is not reset).
            var ids = state.Cards.Select(c => c.Uuid).ToList();
            if (!ids.SequenceEqual(cardUis.Keys.ToList(), StringComparer.OrdinalIgnoreCase) || cardsPanel.Children.Count == 0)
            {
                cardUis.Clear();
                cardsPanel.Children.Clear();
                foreach (var c in state.Cards) cardsPanel.Children.Add(BuildCard(c));
                if (state.Cards.Count > 0)
                    foreach (string o in state.Others)
                        cardsPanel.Children.Add(Ui.Card(Ui.Stack(4, Ui.Text(o, "Text", true, 14), Ui.Para("Not an NVIDIA card: Tweak Bench cannot limit its power. Built-in graphics draw little power anyway.", "Muted", 12))));
            }
            foreach (var c in state.Cards) UpdateCard(cardUis[c.Uuid], c);
        }

        string OthersText()
        {
            return state.Others.Count == 0 ? "" : " Other graphics here: " + string.Join(", ", state.Others) + " (not NVIDIA, so no power limit control).";
        }

        string StartupLine()
        {
            if (state.Startup.Count == 0) return keepBox.IsChecked == true ? "Nothing is set again at start-up: every card is at its default limit." : "";
            var parts = new List<string>();
            foreach (var kv in state.Startup)
            {
                var card = state.Cards.FirstOrDefault(c => c.Uuid.Equals(kv.Key, StringComparison.OrdinalIgnoreCase));
                parts.Add((card != null ? card.Name : "a card that is no longer here") + " " + kv.Value + " W");
            }
            return "At every start-up and sign-in: " + string.Join(", ", parts) + ".";
        }

        void UpdatePreview()
        {
            if (state == null || percentBox == null) return;
            int pct = Percents[Math.Max(0, percentBox.SelectedIndex)];
            var parts = state.Cards.Where(c => c.CanLimit).Select(c =>
            {
                int w = GpuPower.PercentOfDefault(c, pct);
                double wanted = c.DefaultWhole * pct / 100.0;
                return Short(c.Name) + " " + w + " W" + (w > wanted + 0.5 ? " (its lowest)" : "");
            }).ToList();
            allPreview.Text = parts.Count == 0 ? "" : "That would be: " + string.Join(", ", parts) + ".";
        }

        static string Short(string name)
        {
            return name.Replace("NVIDIA ", "").Replace("GeForce ", "").Trim();
        }

        FrameworkElement BuildCard(GpuPowerInfo c)
        {
            var ui = new CardUi { Info = c };
            var head = new DockPanel { LastChildFill = true };
            ui.Pill = Ui.Pill("", "Muted", "BtnBg");
            ui.Pill.Margin = new Thickness(10, 0, 0, 0);
            DockPanel.SetDock(ui.Pill, Dock.Right);
            head.Children.Add(ui.Pill);
            head.Children.Add(Ui.Text(c.Name, "Text", true, 15, true));
            ui.Now = Ui.Text("", "Text", false, 13, true);
            ui.Limits = Ui.Para("", "Muted", 12);
            ui.Range = Ui.Para("", "Muted", 12);
            var stack = Ui.Stack(4, head, ui.Now, ui.Limits, ui.Range);
            if (c.CanLimit)
            {
                ui.Slider = new Slider { Minimum = c.LowestW, Maximum = c.HighestW, SmallChange = 5, LargeChange = 25, TickFrequency = 5, IsSnapToTickEnabled = false, Width = 320, VerticalAlignment = VerticalAlignment.Center, ToolTip = "Drag to choose a limit, then press Apply" };
                ui.Box = new TextBox { Width = 70, VerticalAlignment = VerticalAlignment.Center, ToolTip = "Limit in watts (" + c.LowestW + " to " + c.HighestW + ")" };
                var unit = Ui.Text("W", "Muted", false, 13);
                unit.VerticalAlignment = VerticalAlignment.Center;
                bool syncing = false;
                ui.Slider.ValueChanged += (s, e) =>
                {
                    if (syncing) return;
                    syncing = true;
                    int w = (int)(Math.Round(ui.Slider.Value / 5.0) * 5);
                    w = Math.Max(c.LowestW, Math.Min(c.HighestW, w));
                    ui.Box.Text = w.ToString(CultureInfo.CurrentCulture);
                    ui.Edited = true;
                    syncing = false;
                };
                ui.Box.TextChanged += (s, e) =>
                {
                    if (syncing) return;
                    int w;
                    if (!int.TryParse(ui.Box.Text.Trim(), NumberStyles.Integer, CultureInfo.CurrentCulture, out w)) return;
                    ui.Edited = true;
                    syncing = true;
                    ui.Slider.Value = Math.Max(c.LowestW, Math.Min(c.HighestW, w));
                    syncing = false;
                };
                ui.Box.KeyDown += (s, e) => { if (e.Key == Key.Enter) ApplyOne(ui); };
                ui.Apply = Ui.IconButton("", "Apply", () => ApplyOne(ui), "Primary", "Set this card's limit");
                ui.Reset = Ui.IconButton("", "Reset to default", () => ResetOne(ui), "Ghost", "Put this card back to its default limit");
                var row = Ui.Row(10, ui.Slider, ui.Box, unit, ui.Apply, ui.Reset);
                row.Margin = new Thickness(0, 8, 0, 0);
                stack.Children.Add(row);
            }
            else stack.Children.Add(Ui.Note("The driver does not report a power range for this card, so its limit cannot be changed here.", "Info"));
            cardUis[c.Uuid] = ui;
            var card = Ui.Card(stack);
            card.Margin = new Thickness(0, 0, 0, 10);
            return card;
        }

        void UpdateCard(CardUi ui, GpuPowerInfo c)
        {
            ui.Info = c;
            ui.Now.Text = "Drawing " + GpuPower.W(c.DrawW) + " now";
            string limits = "Limit " + GpuPower.W(c.LimitW) + " · default " + GpuPower.W(c.DefaultW);
            int keep;
            if (state.Startup.TryGetValue(c.Uuid, out keep)) limits += " · set to " + keep + " W at every start-up";
            ui.Limits.Text = limits;
            if (c.CanLimit)
            {
                string range = "Allowed: " + c.LowestW + " to " + c.HighestW + " W.";
                if (!double.IsNaN(c.DefaultW) && c.MinW > c.DefaultW * 0.6) range += " NVIDIA does not let this card go lower than " + c.LowestW + " W (" + Math.Round(c.MinW * 100 / c.DefaultW) + "% of its default).";
                if (!double.IsNaN(c.DefaultW) && c.MaxW > c.DefaultW + 0.5) range += " Above " + c.DefaultWhole + " W is more than the default; Tweak Bench sets it only if you ask.";
                ui.Range.Text = range;
            }
            else ui.Range.Text = "";
            Ui.Ref(ui.Pill, Border.BackgroundProperty, c.IsLimited ? "WarnBg" : "GoodBg");
            var pt = (TextBlock)ui.Pill.Child;
            pt.Text = c.IsLimited ? "Limited to " + GpuPower.W(c.LimitW) : !double.IsNaN(c.LimitW) && !double.IsNaN(c.DefaultW) && c.LimitW > c.DefaultW + 0.5 ? "Above default" : "Default limit";
            Ui.Ref(pt, TextBlock.ForegroundProperty, c.IsLimited ? "Warn" : "Good");
            if (ui.Slider != null)
            {
                if (!ui.Edited && !double.IsNaN(c.LimitW))
                {
                    int w = GpuPower.Clamp(c, c.LimitW);
                    ui.Slider.Value = w;
                    ui.Box.Text = w.ToString(CultureInfo.CurrentCulture);
                    ui.Edited = false;
                }
                ui.Apply.IsEnabled = ui.Reset.IsEnabled = CanChange;
                ui.Slider.IsEnabled = ui.Box.IsEnabled = !Ctx.IsDemo;
            }
        }

        // ------------------------------------------------------------------ changes

        void ApplyOne(CardUi ui)
        {
            if (!CanChange) return;
            int w;
            if (!int.TryParse(ui.Box.Text.Trim(), NumberStyles.Integer, CultureInfo.CurrentCulture, out w) || w < ui.Info.LowestW || w > ui.Info.HighestW)
            {
                Ctx.SetStatus("Type a limit from " + ui.Info.LowestW + " to " + ui.Info.HighestW + " W for " + ui.Info.Name + ".", true);
                return;
            }
            if (w > ui.Info.DefaultWhole && !Ui.Confirm(Ctx.Window, w + " W is more than this card's default limit (" + ui.Info.DefaultWhole + " W). The card may draw more power and run hotter than its maker set it to. Set it anyway?")) return;
            Change(new List<KeyValuePair<GpuPowerInfo, int>> { new KeyValuePair<GpuPowerInfo, int>(ui.Info, w) }, "Setting the GPU power limit");
        }

        void ResetOne(CardUi ui)
        {
            if (!CanChange) return;
            Change(new List<KeyValuePair<GpuPowerInfo, int>> { new KeyValuePair<GpuPowerInfo, int>(ui.Info, GpuPower.Clamp(ui.Info, ui.Info.DefaultWhole)) }, "Resetting the GPU power limit");
        }

        void ApplyAll()
        {
            if (!CanChange) return;
            int pct = Percents[Math.Max(0, percentBox.SelectedIndex)];
            Change(state.Cards.Where(c => c.CanLimit).Select(c => new KeyValuePair<GpuPowerInfo, int>(c, GpuPower.PercentOfDefault(c, pct))).ToList(), "Setting GPU power limits");
        }

        void ResetAll()
        {
            if (!CanChange) return;
            Change(state.Cards.Where(c => c.CanLimit).Select(c => new KeyValuePair<GpuPowerInfo, int>(c, GpuPower.Clamp(c, c.DefaultWhole))).ToList(), "Resetting GPU power limits");
        }

        void Change(List<KeyValuePair<GpuPowerInfo, int>> items, string what)
        {
            if (items.Count == 0) return;
            working = true;
            Render();
            string smi = state.Smi;
            bool keep = keepBox.IsChecked == true;
            var results = new List<GpuLimitResult>();
            string taskError = null;
            GpuPowerState after = null;
            Ctx.RunInBackground(what, () =>
            {
                foreach (var kv in items) results.Add(GpuPower.SetLimit(Ctx.System, smi, kv.Key, kv.Value));
                after = GpuPower.Read(Ctx.System, smi, state.Others);
                if (keep && after.Error == null) taskError = GpuPower.SaveStartup(Ctx.System, smi, GpuPower.LimitsToKeep(after.Cards));
                after.Startup = GpuPower.ReadStartup(Ctx.System);
            }, () =>
            {
                working = false;
                foreach (var ui in cardUis.Values) ui.Edited = false;
                if (after != null) state = after;
                Render();
                var failed = results.Where(r => !r.Ok).ToList();
                if (failed.Count > 0) Ctx.SetStatus(string.Join(" ", failed.Select(r => r.Card.Name + ": " + r.Message)), true);
                else if (taskError != null) Ctx.SetStatus(taskError, true);
                else Ctx.SetStatus(Summary(results), false);
            }, ex =>
            {
                working = false;
                Render();
                Ctx.SetStatus(what + " failed: " + ex.Message, true);
            });
        }

        static string Summary(List<GpuLimitResult> results)
        {
            return string.Join(" ", results.Select(r => Short(r.Card.Name) + " limit set to " + r.Watts + " W.")) ;
        }

        void KeepChanged(bool on)
        {
            if (suppressKeep) return;
            Ctx.Settings.GpuPowerAtStartup = on;
            Ctx.SaveSettings();
            if (!CanChange)
            {
                if (!Ctx.IsDemo) Ctx.SetStatus("Changing the startup task needs administrator rights.", true);
                return;
            }
            string smi = state.Smi;
            var limits = on ? GpuPower.LimitsToKeep(state.Cards) : new Dictionary<string, int>();
            string error = null;
            Dictionary<string, int> startup = null;
            working = true;
            Render();
            Ctx.RunInBackground(on ? "Saving the GPU startup task" : "Removing the GPU startup task", () =>
            {
                error = GpuPower.SaveStartup(Ctx.System, smi, limits);
                startup = GpuPower.ReadStartup(Ctx.System);
            }, () =>
            {
                working = false;
                if (startup != null) state.Startup = startup;
                Render();
                if (error != null) Ctx.SetStatus(error, true);
                else if (!on) Ctx.SetStatus("The limits are no longer set again at start-up. The current limits stay until Windows restarts.", false);
                else if (limits.Count == 0) Ctx.SetStatus("Every card is at its default limit, so nothing needs setting at start-up yet. Limits you apply from now on will be.", false);
                else Ctx.SetStatus("The current limits will be set again every time Windows starts.", false);
            });
        }

        void Copy()
        {
            if (state == null) return;
            Ui.CopyText("Tweak Bench " + Release.Version + " GPU power limit\r\n" + GpuPower.Report(state));
            Ctx.SetStatus("The numbers were copied.", false);
        }
    }
}
