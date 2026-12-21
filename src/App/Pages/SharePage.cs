using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using TweakBench.Core;
using TweakBench.Tools;

namespace TweakBench.App
{
    /// <summary>
    /// Other PCs: find Tweak Bench on other PCs on the same network, pair with a code, see which settings they have and tick the ones to copy
    /// here (then the normal Review & apply). Sharing this PC's own settings is a switch (the background agent). Export / import stays the way
    /// to move a setup without a network.
    /// </summary>
    public sealed class SharePage : PageBase
    {
        readonly TweakModel model;
        readonly Action openReview;
        string folder;
        ShareIdentity me;

        CheckBox shareBox;
        TextBlock shareText;
        readonly StackPanel shareNotes = new StackPanel();
        readonly StackPanel pairedPanel = new StackPanel();
        readonly StackPanel foundPanel = new StackPanel();
        readonly StackPanel comparePanel = new StackPanel();
        TextBlock searchText;
        Button searchButton;
        bool suppress, syncing, searching, checkingThisPc;

        List<ShareFound> found = new List<ShareFound>();
        List<SharePeer> peers = new List<SharePeer>();
        DateTime searchedAt = DateTime.MinValue;

        ShareComparison comparison;
        readonly List<KeyValuePair<ShareDiff, CheckBox>> ticks = new List<KeyValuePair<ShareDiff, CheckBox>>();
        TextBlock tickSummary;
        Button applyButton, saveButton;

        public SharePage(UiContext ctx, TweakModel model, Action openReview) : base(ctx)
        {
            this.model = model;
            this.openReview = openReview;
        }

        public override string Id { get { return "share"; } }
        public override string Title { get { return "Other PCs"; } }
        public override string Subtitle { get { return "See which settings your other PCs on this network have, and tick the ones to copy here."; } }
        public override string Glyph { get { return "\uE8CE"; } }

        /// <summary>Called once when Tweak Bench opens: when sharing is wanted, makes sure this version runs the agent. Quiet unless something fails.</summary>
        public static void EnsureOnStart(UiContext ctx)
        {
            if (ctx.IsDemo || !ctx.Settings.Sharing) return;
            Task.Run(() =>
            {
                string error;
                if (!ShareAgentControl.Sync(true, NotificationPanel.AppExePath, Release.Version, out error) && error.Length > 0) ctx.SetStatus("Sharing: " + error, true);
            });
        }

        ShareIdentity Me()
        {
            if (me == null) me = ShareIdentity.Load(folder, Ctx.Engine.MachineId);
            return me;
        }

        ShareClient Client() { return new ShareClient(folder, Me()) { Name = Environment.MachineName }; }

        protected override FrameworkElement Build()
        {
            folder = SharePaths.Folder;
            var root = new StackPanel();
            root.Children.Add(ToolsUi.Intro("Tweak Bench on your other PCs can show which settings they have, so you can copy the ones you want to this PC. You pick yes or no for each setting, then review the changes as usual. PCs are paired once with a code, so nothing else on the network can read them, and a PC only ever reads: another PC can never change this one. Export / import configuration (in the ⋯ menu) still works for PCs that are not on the same network."));

            // This PC: share or not, and pairing.
            shareBox = new CheckBox { Content = Ui.Text("Let my paired PCs see this PC's settings", "Text", true, 14), ToolTip = "Runs a small background service (Tweak Bench.exe --share-agent, normal rights, starts when you sign in) that answers paired PCs on this network." };
            Ui.Style(shareBox, "Switch");
            shareBox.Checked += (s, e) => { if (!suppress) OnToggle(); };
            shareBox.Unchecked += (s, e) => { if (!suppress) OnToggle(); };
            shareText = Ui.Para("", "Muted", 12.5);
            var pairButton = Ui.IconButton("\uE71B", "Pair a new PC…", PairNew, "Primary", "Show a code to type on your other PC");
            root.Children.Add(ToolsUi.GroupCard("This PC", "Other PCs can only read this PC's settings, and only after you pair them here.", new UIElement[] { shareBox, shareText, shareNotes, Ui.Row(10, pairButton) }));

            // Paired PCs.
            root.Children.Add(ToolsUi.GroupCard("Paired PCs", "Compare settings reads the other PC's settings now. That PC must be on, with sharing turned on.", new UIElement[] { pairedPanel }));

            // On this network.
            searchButton = Ui.IconButton(Icons.Refresh, "Search again", Search, "Ghost", "Ask the network which PCs run Tweak Bench with sharing on");
            var byAddress = Ui.Button("Connect by address…", ConnectByAddress, "Link", "Pair with a PC that does not show up in the search (some routers and mesh systems block the search)");
            searchText = Ui.Para("", "Muted", 12.5);
            root.Children.Add(ToolsUi.GroupCard("On this network", "PCs with Tweak Bench sharing turned on. Pair with one to see its settings.", new UIElement[] { Ui.Row(10, searchButton, byAddress), searchText, foundPanel }));

            root.Children.Add(comparePanel);

            if (Ctx.IsDemo) ShowDemo();
            return root;
        }

        public override void Shown()
        {
            if (Ctx.IsDemo) return;
            RefreshThisPc();
            RenderPaired();
            if (DateTime.Now - searchedAt > TimeSpan.FromSeconds(30)) Search();
        }

        // ------------------------------------------------------------------ this PC

        void RefreshThisPc()
        {
            if (checkingThisPc || syncing) return;
            checkingThisPc = true;
            bool on = Ctx.Settings.Sharing;
            ISystem sys = Ctx.System;
            Task.Run(() =>
            {
                bool running = false, fw = true;
                ShareAgentStatus st = null;
                List<string> pub = new List<string>();
                try
                {
                    running = ShareAgentControl.IsRunning();
                    st = ShareAgentStatus.Read();
                    if (on) { fw = ShareFirewall.Exists(sys); pub = ShareFirewall.PublicNetworks(sys); }
                }
                catch (Exception) { }
                Ctx.OnUi(() => { checkingThisPc = false; RenderThisPc(Ctx.Settings.Sharing, running, st, fw, pub); });
            });
        }

        void RenderThisPc(bool on, bool running, ShareAgentStatus st, bool firewallOk, List<string> publicNetworks)
        {
            suppress = true;
            shareBox.IsChecked = on;
            suppress = false;
            shareBox.IsEnabled = !syncing;
            shareNotes.Children.Clear();
            if (!on)
            {
                shareText.Text = "Off. Other PCs cannot see this PC's settings. You can still copy settings from PCs that share theirs.";
                return;
            }
            if (running && st != null && st.State == "listening")
            {
                string last = st.LastAskedBy.Length > 0 && st.LastAsked != DateTime.MinValue ? " Last read by " + st.LastAskedBy + " " + When(st.LastAsked) + "." : "";
                shareText.Text = "On. Paired PCs can see this PC's settings whenever it is on and you are signed in." + last;
            }
            else if (running) shareText.Text = "On, but not reachable yet. " + (st != null && st.LastError.Length > 0 ? st.LastError : "Starting…");
            else shareText.Text = "On, but the sharing service is not running. Turn the switch off and on again to start it.";

            if (!firewallOk)
            {
                var note = Ui.Note(Ctx.IsElevated
                    ? "Windows Firewall needs a rule so your other PCs can reach this one. The rule only allows Tweak Bench, only from this local network, and only on private networks."
                    : "Windows Firewall needs a rule so your other PCs can reach this one. Adding it needs administrator rights.", "Warn");
                Button fix = Ctx.IsElevated
                    ? Ui.Button("Allow in Windows Firewall", AllowFirewall, "Primary")
                    : Ui.IconButton(Icons.Shield, "Run as administrator", () => Ctx.RunAsAdmin(), "Ghost", "Reopen Tweak Bench with administrator rights");
                var box = Ui.Stack(8, note, fix);
                box.Margin = new Thickness(0, 8, 0, 4);
                shareNotes.Children.Add(box);
            }
            if (publicNetworks != null && publicNetworks.Count > 0)
            {
                string names = string.Join(", ", publicNetworks);
                var note = Ui.Note("Windows treats " + names + " as a public network, where sharing is blocked. If this is your home network, make it private: Settings > Network & internet > " + publicNetworks[0] + " > Network profile type > Private network.", "Warn");
                var open = Ui.Button("Open network settings", () => OpenSettings("ms-settings:network-status"), "Ghost");
                var box = Ui.Stack(8, note, open);
                box.Margin = new Thickness(0, 8, 0, 4);
                shareNotes.Children.Add(box);
            }
        }

        void OpenSettings(string uri)
        {
            try { Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true })?.Dispose(); }
            catch (Exception ex) { Ctx.SetStatus("Could not open Settings: " + ex.Message, true); }
        }

        void OnToggle()
        {
            bool want = shareBox.IsChecked == true;
            Ctx.Settings.Sharing = want;
            Ctx.SaveSettings();
            syncing = true;
            shareBox.IsEnabled = false;
            shareText.Text = want ? "Turning sharing on…" : "Turning sharing off…";
            string exe = NotificationPanel.AppExePath;
            bool elevated = Ctx.IsElevated;
            ISystem sys = Ctx.System;
            string dir = folder;
            Task.Run(() =>
            {
                string error, fwError = null;
                bool ok = ShareAgentControl.Sync(want, exe, Release.Version, out error);
                try
                {
                    if (want && elevated && !ShareFirewall.Exists(sys)) fwError = ShareFirewall.Allow(sys, exe);
                    if (!want) { PairingWindow.Close(dir); if (elevated) ShareFirewall.Remove(sys); }
                }
                catch (Exception ex) { fwError = ex.Message; }
                Ctx.OnUi(() =>
                {
                    syncing = false;
                    shareBox.IsEnabled = true;
                    if (!ok && error.Length > 0) Ctx.SetStatus("Sharing: " + error, true);
                    else if (fwError != null) Ctx.SetStatus("Sharing is on, but " + fwError, true);
                    else Ctx.SetStatus(want ? "Sharing is on. It also starts when you sign in." : "Sharing is off and removed from sign-in.", false);
                    RefreshThisPc();
                });
            });
        }

        void AllowFirewall()
        {
            string exe = NotificationPanel.AppExePath, error = null;
            ISystem sys = Ctx.System;
            Ctx.RunInBackground("Adding the firewall rule", () => error = ShareFirewall.Allow(sys, exe), () =>
            {
                if (error != null) Ctx.SetStatus(error, true);
                else Ctx.SetStatus("Windows Firewall now lets your other PCs on this network reach Tweak Bench here.", false);
                RefreshThisPc();
            });
        }

        // ------------------------------------------------------------------ pairing (this PC shows the code)

        void PairNew()
        {
            if (Ctx.IsDemo) return;
            if (!Ctx.Settings.Sharing)
            {
                if (!Ui.Confirm(Ctx.Window, "Pairing lets the other PC read this PC's settings, so sharing will be turned on.\n\nTurn sharing on and show a code?")) return;
                shareBox.IsChecked = true;   // starts the agent (OnToggle)
            }
            PairingState state;
            try { state = PairingWindow.Open(folder, DateTime.UtcNow); }
            catch (Exception ex) { Ctx.SetStatus("Could not make a pairing code: " + ex.Message, true); return; }
            ShowCodeDialog(state);
            RenderPaired();
        }

        void ShowCodeDialog(PairingState first)
        {
            PairingState state = first;
            Window w = DialogHelpers.Create(Ctx, "Pair a new PC", 540, 400);
            var panel = new StackPanel { Margin = new Thickness(24, 22, 24, 20) };
            panel.Children.Add(Ui.Heading("Pair a new PC"));
            var how = Ui.Para("On your other PC, open Tweak Bench > Other PCs. Find " + Environment.MachineName + " under On this network, press Pair and type this code:");
            how.Margin = new Thickness(0, 6, 0, 0);
            panel.Children.Add(how);
            var code = new TextBlock { FontSize = 40, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 14, 0, 6), HorizontalAlignment = HorizontalAlignment.Center, FontFamily = new System.Windows.Media.FontFamily("Consolas") };
            Ui.Ref(code, TextBlock.ForegroundProperty, "AccentText");
            panel.Children.Add(code);
            var expires = Ui.Para("", "Muted", 12.5);
            expires.HorizontalAlignment = HorizontalAlignment.Center;
            panel.Children.Add(expires);
            var result = Ui.Para("", "Text");
            result.Margin = new Thickness(0, 10, 0, 0);
            panel.Children.Add(result);
            var again = Ui.Button("New code", null, "Ghost");
            var close = Ui.Button("Close", () => w.Close(), "Ghost");
            close.IsCancel = true;
            close.Margin = new Thickness(8, 0, 0, 0);
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 18, 0, 0) };
            buttons.Children.Add(again);
            buttons.Children.Add(close);
            panel.Children.Add(buttons);
            w.Content = panel;

            bool done = false;
            Action show = () =>
            {
                code.Text = PairingWindow.Pretty(state.Code);
                code.Opacity = 1;
                expires.Text = "The code works once, until " + state.Expires.ToLocalTime().ToString("t", CultureInfo.CurrentCulture) + ".";
                result.Text = "Waiting for the other PC…";
            };
            show();
            again.Click += (s, e) =>
            {
                try { state = PairingWindow.Open(folder, DateTime.UtcNow); done = false; close.Content = "Close"; show(); }
                catch (Exception ex) { result.Text = "Could not make a new code: " + ex.Message; }
            };
            var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            timer.Tick += (s, e) =>
            {
                if (done) return;
                PairingState now = PairingWindow.Read(folder);
                if (now.Result == "paired")
                {
                    done = true;
                    code.Opacity = 0.35;
                    expires.Text = "";
                    result.Text = "Paired with " + now.PeerName + ". It can now see this PC's settings, and this PC can see its settings when sharing is on there.";
                    close.Content = "Done";
                    RenderPaired();
                }
                else if (now.Result == "wrong-code" || now.Result == "failed")
                {
                    code.Opacity = 0.35;
                    result.Text = (now.Result == "wrong-code" ? now.PeerName + " typed a code that did not match." : "Pairing with " + now.PeerName + " did not finish.") + " Each code works once: press New code to try again.";
                }
                else if (now.Code.Length == 0 && now.Result == "") { code.Opacity = 0.35; result.Text = "The code is no longer valid. Press New code."; }
                else if (now.Code.Length == 6 && !now.IsOpen(DateTime.UtcNow)) { code.Opacity = 0.35; result.Text = "The code expired. Press New code."; }
                else if (now.Result == "trying") result.Text = "Checking the code…";
            };
            timer.Start();
            w.Closed += (s, e) => { timer.Stop(); PairingWindow.Close(folder); };
            w.ShowDialog();
        }

        // ------------------------------------------------------------------ pairing (the other PC shows the code)

        void PairWith(ShareFound f)
        {
            string code = DialogHelpers.Prompt(Ctx, "Pair with " + f.Name, "On " + f.Name + ", open Tweak Bench > Other PCs and press Pair a new PC. Type the 6-digit code it shows.", "", "Pair");
            if (code == null) return;
            DoPair(f.Address, code, f.Name);
        }

        void ConnectByAddress()
        {
            if (Ctx.IsDemo) return;
            string host = DialogHelpers.Prompt(Ctx, "Connect by address", "Type the other PC's name or IP address, for example 192.168.1.20. Sharing must be on there.", "", "Next");
            if (host == null) return;
            string code = DialogHelpers.Prompt(Ctx, "Pair with " + host, "On " + host + ", open Tweak Bench > Other PCs and press Pair a new PC. Type the 6-digit code it shows.", "", "Pair");
            if (code == null) return;
            DoPair(host, code, host);
        }

        void DoPair(string host, string code, string name)
        {
            SharePeer peer = null;
            Ctx.RunInBackground("Pairing with " + name, () => peer = Client().Pair(host, code, name), () =>
            {
                Ctx.SetStatus("Paired with " + peer.Name + ". Press Compare settings to see its settings.", false);
                RenderPaired();
                RenderFound();
            }, ex =>
            {
                if (ex is ShareException) Ui.Info(Ctx.Window, ex.Message, "Pairing did not work");
                else Ctx.SetStatus("Pairing with " + name + " failed: " + ex.Message, true);
            });
        }

        // ------------------------------------------------------------------ lists

        void Search()
        {
            if (searching || Ctx.IsDemo) return;
            searching = true;
            searchButton.IsEnabled = false;
            searchText.Text = "Searching the network…";
            List<ShareFound> list = null;
            string error = null;
            Task.Run(() =>
            {
                try { list = Client().Discover(1500); } catch (Exception ex) { error = ex.Message; }
                Ctx.OnUi(() =>
                {
                    searching = false;
                    searchButton.IsEnabled = true;
                    searchedAt = DateTime.Now;
                    if (list != null) found = list;
                    searchText.Text = error != null ? "The search did not work: " + error : "";
                    RenderPaired();
                    RenderFound();
                });
            });
        }

        void RenderPaired()
        {
            if (!Ctx.IsDemo)
            {
                try { peers = new PeerStore(folder).List(); } catch (Exception) { peers = new List<SharePeer>(); }
            }
            pairedPanel.Children.Clear();
            if (peers.Count == 0)
            {
                pairedPanel.Children.Add(Ui.Para("No paired PCs yet. Turn on sharing on the other PC, then pair with it below using the code it shows.", "Muted", 12.5));
                return;
            }
            foreach (SharePeer p in peers)
            {
                SharePeer peer = p;
                ShareFound live = found.FirstOrDefault(f => f.Id == peer.Id);
                var parts = new List<string> { "Paired " + When(peer.Paired.ToLocalTime()) };
                if (live != null) parts.Add("on the network now at " + live.Address + (live.Version.Length > 0 ? " (Tweak Bench " + live.Version + ")" : ""));
                else if (peer.LastSeen != DateTime.MinValue) parts.Add("last reached " + When(peer.LastSeen.ToLocalTime()) + (peer.Address.Length > 0 ? " at " + peer.Address : ""));
                var info = Ui.Stack(2, Ui.Text(peer.Name, "Text", true, 14), Ui.Para(string.Join("  ·  ", parts), "Muted", 12.5));
                var compare = Ui.Button("Compare settings", () => Compare(peer), "Primary", "Read " + peer.Name + "'s settings now");
                var unpair = Ui.Button("Unpair", () => Unpair(peer), "Ghost", "Forget this pairing on both PCs");
                pairedPanel.Children.Add(ListRow(info, Ui.Row(8, compare, unpair)));
            }
        }

        void RenderFound()
        {
            foundPanel.Children.Clear();
            var paired = new HashSet<string>(peers.Select(p => p.Id));
            var others = found.Where(f => !paired.Contains(f.Id)).ToList();
            if (others.Count == 0)
            {
                if (searching) return;
                string text = found.Count > 0
                    ? "No other unpaired PCs answered."
                    : "No other PCs answered. Turn on sharing in Tweak Bench on the other PC (this same page), then press Search again. If it still does not show, use Connect by address.";
                foundPanel.Children.Add(Ui.Para(text, "Muted", 12.5));
                return;
            }
            foreach (ShareFound f in others)
            {
                ShareFound pc = f;
                var title = Ui.Row(8, Ui.Text(pc.Name, "Text", true, 14));
                if (pc.Pairing)
                {
                    var pill = ToolsUi.StatusPill("Showing a code", "info");
                    pill.Margin = new Thickness(8, 0, 0, 0);
                    pill.VerticalAlignment = VerticalAlignment.Center;
                    title.Children.Add(pill);
                }
                var info = Ui.Stack(2, title, Ui.Para(pc.Address + (pc.Version.Length > 0 ? "  ·  Tweak Bench " + pc.Version : ""), "Muted", 12.5));
                var pair = Ui.Button("Pair…", () => PairWith(pc), pc.Pairing ? "Primary" : "Ghost", "Type the code " + pc.Name + " shows");
                foundPanel.Children.Add(ListRow(info, pair));
            }
        }

        static Border ListRow(FrameworkElement left, FrameworkElement right)
        {
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            left.Margin = new Thickness(0, 0, 12, 0);
            left.VerticalAlignment = VerticalAlignment.Center;
            right.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(right, 1);
            grid.Children.Add(left);
            grid.Children.Add(right);
            var border = new Border { Child = grid, Padding = new Thickness(2, 10, 2, 10), BorderThickness = new Thickness(0, 1, 0, 0) };
            Ui.Ref(border, Border.BorderBrushProperty, "Border");
            return border;
        }

        static string When(DateTime local)
        {
            if (local == DateTime.MinValue) return "";
            if (local.Date == DateTime.Today) return "today at " + local.ToString("t", CultureInfo.CurrentCulture);
            if (local.Date == DateTime.Today.AddDays(-1)) return "yesterday at " + local.ToString("t", CultureInfo.CurrentCulture);
            return local.ToString("d", CultureInfo.CurrentCulture);
        }

        void Unpair(SharePeer peer)
        {
            if (!Ui.Confirm(Ctx.Window, "Unpair " + peer.Name + "?\n\nThe two PCs stop seeing each other's settings. If " + peer.Name + " is on, it forgets this PC too. Nothing else changes.")) return;
            ShareFound live = found.FirstOrDefault(f => f.Id == peer.Id);
            string host = live != null ? live.Address : peer.Address;
            bool told = false;
            Ctx.RunInBackground("Unpairing " + peer.Name, () => told = Client().Unpair(peer, host), () =>
            {
                Ctx.SetStatus("Unpaired " + peer.Name + "." + (told ? "" : " It was not reachable, so it still lists this PC until you unpair there too; it can no longer read anything here."), false);
                if (comparison != null && comparison.Theirs != null && comparison.Theirs.Id == peer.Id) { comparison = null; comparePanel.Children.Clear(); }
                RenderPaired();
                RenderFound();
            });
        }

        // ------------------------------------------------------------------ comparing

        void Compare(SharePeer peer)
        {
            ShareFound live = found.FirstOrDefault(f => f.Id == peer.Id);
            string host = live != null ? live.Address : peer.Address;
            if (string.IsNullOrEmpty(host)) { Ui.Info(Ctx.Window, peer.Name + " has no known address yet. Press Search again with sharing on there."); return; }
            ShareComparison result = null;
            Engine engine = Ctx.Engine;
            Ctx.RunInBackground("Reading settings from " + peer.Name, () =>
            {
                ShareSnapshot snap = Client().Fetch(peer, host);
                result = ShareCompare.Compare(snap, Catalog.Find, t => engine.Status(t));
            }, () => { ShowComparison(result); RenderPaired(); }, ex =>
            {
                if (ex is ShareException) Ui.Info(Ctx.Window, ex.Message, "Could not read " + peer.Name);
                else Ctx.SetStatus("Reading settings from " + peer.Name + " failed: " + ex.Message, true);
            });
        }

        /// <summary>Shows the differences with a yes/no tick for each (also used by the screenshot renderer).</summary>
        public void ShowComparison(ShareComparison c)
        {
            comparison = c;
            comparePanel.Children.Clear();
            ticks.Clear();
            if (c == null) return;
            ShareSnapshot t = c.Theirs;
            string them = t.Name;

            var rows = new List<UIElement>();
            DateTime read;
            string when = DateTime.TryParse(t.CreatedUtc, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out read) ? "Read " + When(read.ToLocalTime()) : "";
            var meta = new[] { when, t.Version.Length > 0 ? "Tweak Bench " + t.Version : "", t.Windows }.Where(s => !string.IsNullOrEmpty(s));
            rows.Add(Ui.Para(string.Join("  ·  ", meta), "Muted", 12.5));

            var counts = new List<string> { Cmd.Plural(c.Same, "setting is", "settings are") + " the same on both PCs" };
            if (c.NotHere > 0) counts.Add(Cmd.Plural(c.NotHere, "setting", "settings") + " from " + them + "'s newer Tweak Bench are not in this version");
            if (c.Diffs.Count == 0)
            {
                var good = Ui.Note("This PC already has the same settings as " + them + ". " + string.Join("; ", counts) + ".", "Good");
                good.Margin = new Thickness(0, 8, 0, 0);
                rows.Add(good);
            }
            else
            {
                var intro = Ui.Para(Cmd.Plural(c.Diffs.Count, "setting is", "settings are") + " different. Tick yes for each one to copy here. Settings that were changed with Tweak Bench on " + them + " start ticked; ones that depend on the PC itself never do. " + string.Join("; ", counts) + ".", "Text");
                intro.Margin = new Thickness(0, 8, 0, 6);
                rows.Add(intro);
                applyButton = Ui.Button("Review & apply", ApplyTicked, "Primary", "Stage the ticked settings and review them before anything changes");
                saveButton = Ui.IconButton(Icons.Save, "Save as profile…", SaveTicked, "Ghost", "Keep the ticked settings as a profile (History > Profiles) to apply later, export, or use on another PC");
                var suggested = Ui.Button("Tick suggested", () => SetTicks(d => d.Suggested), "Link");
                var all = Ui.Button("Tick all", () => SetTicks(d => !d.Hardware), "Link", "Every setting that can be copied, except the ones that depend on the PC");
                var none = Ui.Button("Tick none", () => SetTicks(d => false), "Link");
                tickSummary = Ui.Text("", "Muted", false, 12.5);
                tickSummary.VerticalAlignment = VerticalAlignment.Center;
                var bar = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
                foreach (FrameworkElement el in new FrameworkElement[] { applyButton, saveButton, suggested, all, none, tickSummary })
                {
                    el.Margin = new Thickness(0, 4, 12, 4);
                    bar.Children.Add(el);
                }
                rows.Add(bar);

                foreach (ShareDiff d in c.Diffs)
                {
                    string why = d.Note;
                    bool can = d.CanApply;
                    if (can && d.Tweak.NeedsAdmin && !Ctx.IsElevated && !Ctx.IsDemo) { can = false; why = "Needs administrator rights: reopen Tweak Bench as administrator to copy it." + (why.Length > 0 ? " " + why : ""); }
                    string wrong = model.WrongUserReason(d.Tweak);
                    if (can && wrong != null) { can = false; why = "Not from this Windows account. " + why; }
                    string line = them + ": " + (d.TurnOn ? "on" : "off") + "  ·  This PC: " + HereText(d.Here) + "  ·  " + (d.TurnOn ? "copying turns it on here" : "copying turns it off here");
                    FrameworkElement pill = d.Hardware ? ToolsUi.StatusPill("Depends on the PC", "warn")
                        : !d.CanApply ? ToolsUi.StatusPill("Not available here", "muted")
                        : d.ByTweakBench ? ToolsUi.StatusPill("Set with Tweak Bench", "info")
                        : ToolsUi.StatusPill("Windows setting there", "muted");
                    CheckBox box;
                    rows.Add(ToolsUi.CheckRow(out box, d.Tweak.Title, line, why, pill));
                    box.IsChecked = can && d.Suggested;
                    box.IsEnabled = can;
                    box.Checked += (s, e) => UpdateTicks();
                    box.Unchecked += (s, e) => UpdateTicks();
                    ticks.Add(new KeyValuePair<ShareDiff, CheckBox>(d, box));
                }
            }

            if (t.Hardware != null && t.Hardware.Count > 0)
            {
                var hw = new StackPanel { Margin = new Thickness(0, 12, 0, 0) };
                hw.Children.Add(Ui.Text("Only on " + them + " (tied to its parts, never copied)", "Text", true, 13.5));
                foreach (ShareHardwareItem h in t.Hardware)
                {
                    var p = Ui.Para(h.Title + ": " + h.Detail, "Muted", 12.5);
                    p.Margin = new Thickness(0, 3, 0, 0);
                    hw.Children.Add(p);
                }
                var tip = Ui.Para("Set these on this PC's own page (for example Tools > GPU power limit) if you want them here too.", "Muted", 12);
                tip.Margin = new Thickness(0, 4, 0, 0);
                hw.Children.Add(tip);
                rows.Add(hw);
            }

            var close = Ui.Button("Close", () => { comparison = null; comparePanel.Children.Clear(); }, "Ghost");
            close.HorizontalAlignment = HorizontalAlignment.Left;
            close.Margin = new Thickness(0, 12, 0, 0);
            rows.Add(close);
            comparePanel.Children.Add(ToolsUi.GroupCard("Settings on " + them, null, rows));
            UpdateTicks();
        }

        static string HereText(TweakState s)
        {
            switch (s)
            {
                case TweakState.On: return "on";
                case TweakState.Off: return "off";
                case TweakState.Partial: return "partly on";
                case TweakState.Unavailable: return "not available";
                default: return "unknown";
            }
        }

        List<ShareDiff> Ticked() { return ticks.Where(kv => kv.Value.IsChecked == true && kv.Value.IsEnabled).Select(kv => kv.Key).ToList(); }

        void SetTicks(Func<ShareDiff, bool> want)
        {
            foreach (var kv in ticks) if (kv.Value.IsEnabled) kv.Value.IsChecked = want(kv.Key);
            UpdateTicks();
        }

        void UpdateTicks()
        {
            if (tickSummary == null) return;
            int n = Ticked().Count;
            tickSummary.Text = n == 0 ? "Nothing ticked" : Cmd.Plural(n, "setting", "settings") + " ticked";
            if (applyButton != null) { applyButton.IsEnabled = n > 0; applyButton.Content = n > 0 ? "Review & apply " + Cmd.Plural(n, "change", "changes") : "Review & apply"; }
            if (saveButton != null) saveButton.IsEnabled = n > 0;
        }

        void ApplyTicked()
        {
            if (comparison == null || Ctx.IsDemo) return;
            List<PlanItem> plan = ShareComparison.Plan(Ticked());
            if (plan.Count == 0) return;
            model.StagePlan(plan);
            openReview();
        }

        void SaveTicked()
        {
            if (comparison == null || Ctx.IsDemo) return;
            var picked = Ticked();
            if (picked.Count == 0) return;
            string name = DialogHelpers.Prompt(Ctx, "Save as profile", "Give this profile a name. It keeps the " + Cmd.Plural(picked.Count, "ticked setting", "ticked settings") + " from " + comparison.Theirs.Name + ", to review and apply later (History > Profiles), export, or use on another PC.", "From " + comparison.Theirs.Name, "Save");
            if (name == null) return;
            if (System.IO.File.Exists(Ctx.Profiles.PathFor(name)) && !Ui.Confirm(Ctx.Window, "A profile named \"" + name + "\" already exists. Replace it?")) return;
            try
            {
                Ctx.Profiles.Save(comparison.ToProfile(name, picked));
                Ctx.SetStatus("Saved the profile \"" + name + "\" (History > Profiles).", false);
            }
            catch (Exception ex) { Ctx.SetStatus("Could not save the profile: " + ex.Message, true); }
        }

        // ------------------------------------------------------------------ screenshots

        void ShowDemo()
        {
            RenderThisPc(true, true, new ShareAgentStatus { State = "listening", LastAskedBy = "LAPTOP", LastAskedText = NetMonitorLog.Stamp(DateTime.Now.AddMinutes(-12)) }, true, new List<string>());
            string demoId = "0123456789abcdef0123456789abcdef";
            peers = new List<SharePeer>
            {
                new SharePeer { Id = demoId, Name = "STUDIO-PC", Address = "192.168.1.20", PairedUtc = DateTime.UtcNow.AddDays(-3).ToString("o", CultureInfo.InvariantCulture), LastSeenUtc = DateTime.UtcNow.AddMinutes(-2).ToString("o", CultureInfo.InvariantCulture) },
            };
            found = new List<ShareFound>
            {
                new ShareFound { Id = demoId, Name = "STUDIO-PC", Address = "192.168.1.20", Version = "1.16.0" },
                new ShareFound { Id = "fedcba9876543210fedcba9876543210", Name = "LIVING-ROOM", Address = "192.168.1.41", Version = "1.16.0", Pairing = true },
            };
            RenderPaired();
            RenderFound();
            Engine engine = Ctx.Engine;
            ShareSnapshot snap = ShareSnapshots.Demo(Catalog.All, tw => engine.Status(tw).State);
            ShowComparison(ShareCompare.Compare(snap, Catalog.Find, tw => engine.Status(tw)));
        }
    }
}
