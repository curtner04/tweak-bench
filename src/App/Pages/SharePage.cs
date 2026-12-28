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
        Button searchButton, pairButton;
        bool suppress, syncing, searching;
        int refreshId;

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
            ctx.RunInBackground("Checking sharing", () =>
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
            root.Children.Add(ToolsUi.Intro("Compare settings with a PC you trust and review the changes you want to copy here. Other PCs cannot apply settings remotely. Use only trusted Private or Domain networks with Windows Firewall on. For an offline transfer, use Export / import configuration in the ⋯ menu."));

            // This PC: share or not, and pairing.
            shareBox = new CheckBox { Content = Ui.Text("Let my paired PCs see this PC's settings", "Text", true, 14), ToolTip = "Runs a small background service (Tweak Bench.exe --share-agent, normal rights, starts when you sign in) that answers paired PCs on this network." };
            Ui.Style(shareBox, "Switch");
            shareBox.Checked += (s, e) => { if (!suppress) OnToggle(); };
            shareBox.Unchecked += (s, e) => { if (!suppress) OnToggle(); };
            shareText = Ui.Para("", "Muted", 12.5);
            pairButton = Ui.IconButton("\uE71B", "Pair a new PC…", PairNew, "Primary", "Show a code to type on your other PC after turning on sharing");
            pairButton.IsEnabled = shareBox.IsEnabled = false;
            var check = Ui.Button("Check status", RefreshThisPc, "Ghost");
            root.Children.Add(ToolsUi.GroupCard("This PC", "When sharing is on, nearby PCs can discover your PC name, sharing ID, app version and whether you are pairing. Only paired PCs can read your settings.", new UIElement[] { shareBox, shareText, shareNotes, Ui.Row(10, pairButton, check) }));

            // Paired PCs.
            root.Children.Add(ToolsUi.GroupCard("Paired PCs", "Compare settings reads the other PC's settings now. That PC must be on, with sharing turned on.", new UIElement[] { pairedPanel }));

            // On this network.
            searchButton = Ui.IconButton(Icons.Refresh, "Search network", Search, "Ghost", "Ask the network which PCs run Tweak Bench with sharing on");
            var byAddress = Ui.Button("Connect by address…", ConnectByAddress, "Link", "Pair with a PC that does not show up in the search (some routers and mesh systems block the search)");
            searchText = Ui.Para("", "Muted", 12.5);
            root.Children.Add(ToolsUi.GroupCard("On this network", "Search sends a local broadcast to find PCs with sharing on. You can also connect by address without broadcasting.", new UIElement[] { Ui.Row(10, searchButton, byAddress), searchText, foundPanel }));

            root.Children.Add(comparePanel);

            if (Ctx.IsDemo) ShowDemo();
            return root;
        }

        public override void Shown()
        {
            if (Ctx.IsDemo) return;
            if (DateTime.Now - searchedAt > TimeSpan.FromSeconds(30))
            {
                found.Clear();
                foundPanel.Children.Clear();
                if (!searching) searchText.Text = "";
            }
            RefreshThisPc();
            RenderPaired();
        }

        // ------------------------------------------------------------------ this PC

        void RefreshThisPc()
        {
            if (Ctx.IsDemo || syncing) return;
            int id = ++refreshId;
            bool want = Ctx.Settings.Sharing;
            string exe = NotificationPanel.AppExePath;
            ISystem sys = Ctx.System;
            Task.Run(() =>
            {
                string command = ShareAgentControl.StartupCommand();
                bool on = SharePolicy.OptedIn(want, command, exe) && SharePolicy.SavedConsent(exe);
                bool running = ShareAgentControl.IsRunning();
                ShareAgentStatus st = ShareAgentStatus.Read();
                string pause = on ? SharePolicy.BlockReason() : null;
                Ctx.OnUi(() =>
                {
                    if (id == refreshId && !syncing) RenderThisPc(on, running, st, pause, command != null);
                });
                bool needsFirewallAction = on ? !ShareFirewall.Exists(sys) : ShareFirewall.Any(sys);
                if (needsFirewallAction) Ctx.OnUi(() =>
                {
                    if (id == refreshId && !syncing) ShowFirewallAction(on);
                });
            });
        }

        void RenderThisPc(bool on, bool running, ShareAgentStatus st, string pause, bool registered)
        {
            suppress = true;
            shareBox.IsChecked = on;
            suppress = false;
            shareBox.IsEnabled = !syncing && !Ctx.IsDemo;
            pairButton.IsEnabled = on && !syncing && !Ctx.IsDemo && pause == null && running && st != null
                && st.State == "listening" && st.Current(NotificationPanel.AppExePath, Release.Version, DateTime.Now);
            shareNotes.Children.Clear();
            if (!on)
            {
                shareText.Text = running ? "A sharing service is still running. Stop it before starting a new one."
                    : Ctx.Settings.Sharing ? "Sharing needs confirmation on this PC. Turn on the switch to use this copy of Tweak Bench."
                    : "Off. You can still read settings from PCs that share theirs.";
                if (running) shareBox.IsEnabled = false;
                if (running || registered || Ctx.Settings.Sharing)
                    shareNotes.Children.Add(Ui.Button("Stop sharing and remove sign-in", () => ChangeSharing(false), "Ghost"));
                return;
            }
            if (pause != null)
            {
                shareText.Text = "Sharing is enabled. " + pause;
                shareNotes.Children.Add(Ui.Button("Open network settings", () => OpenSettings("ms-settings:network-status"), "Ghost"));
            }
            else if (running && st != null && st.State == "listening" && (Ctx.IsDemo || st.Current(NotificationPanel.AppExePath, Release.Version, DateTime.Now)))
            {
                string last = !string.IsNullOrEmpty(st.LastAskedBy) && st.LastAsked != DateTime.MinValue ? " Last read by " + st.LastAskedBy + " " + When(st.LastAsked) + "." : "";
                shareText.Text = "On. Listening for paired PCs on trusted networks while you are signed in." + last;
            }
            else if (running) shareText.Text = "Sharing is enabled. " + (st != null && st.Current(NotificationPanel.AppExePath, Release.Version, DateTime.Now)
                && !string.IsNullOrEmpty(st.LastError) ? st.LastError : "Waiting for the service to confirm status. Check again shortly.");
            else shareText.Text = "Sharing is enabled. Check status in a few seconds. If the service still hasn't started, turn the switch off and on again.";
        }

        void ShowFirewallAction(bool on)
        {
            var note = Ui.Note((on ? "Windows Firewall may need inbound rules for Tweak Bench on your local subnet, Private and Domain networks only."
                : "Tweak Bench sharing rules are still listed in Windows Firewall. You can remove this copy's rules without turning sharing on.")
                + (Ctx.IsElevated ? "" : " Changing rules requires administrator rights."), "Warn");
            Button fix = Ctx.IsElevated
                ? Ui.Button(on ? "Allow in Windows Firewall" : "Remove firewall rules", () => ChangeFirewall(on), "Ghost")
                : Ui.IconButton(Icons.Shield, "Run as administrator", () => Ctx.RunAsAdmin(), "Ghost", "Reopen Tweak Bench with administrator rights");
            var box = Ui.Stack(8, note, fix);
            box.Margin = new Thickness(0, 8, 0, 4);
            shareNotes.Children.Add(box);
        }

        void OpenSettings(string uri)
        {
            try { Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true })?.Dispose(); }
            catch (Exception ex) { Ctx.SetStatus("Could not open Settings: " + ex.Message, true); }
        }

        void OnToggle()
        {
            ChangeSharing(shareBox.IsChecked == true);
        }

        void SetWorking(string text)
        {
            syncing = true;
            refreshId++;
            pairButton.IsEnabled = shareBox.IsEnabled = false;
            shareNotes.Children.Clear();
            shareText.Text = text;
        }

        void Finish(string text, bool failed)
        {
            syncing = false;
            Ctx.SetStatus(text, failed);
            RefreshThisPc();
        }

        void ChangeSharing(bool want)
        {
            if (Ctx.IsDemo || syncing || Ctx.UpdatePending) { RefreshThisPc(); return; }
            string exe = NotificationPanel.AppExePath;
            bool admin = Ctx.IsElevated;
            if (want)
            {
                if (!string.IsNullOrEmpty(Ctx.Engine.WrongUserReason) || !LensCleanup.SameSessionUser())
                {
                    Ctx.SetStatus("Reopen Tweak Bench as the signed-in Windows user to enable sharing.", true);
                    RefreshThisPc();
                    return;
                }
                if (!Ui.Confirm(Ctx.Window, "Let paired PCs read this PC's settings?\n\nSharing runs in the background, starts when you sign in and continues when you close the window. PCs on the network can discover this PC's name, sharing ID, app version and pairing status.\n\nPaired PCs, including existing pairings, can also see your Windows version, tweak states, which settings Tweak Bench touched and any GPU power limits. They cannot apply changes here.\n\nSharing pauses on public or unverified networks and resumes on trusted Private or Domain networks with Windows Firewall on."
                    + (admin ? " If needed, Tweak Bench will add local-subnet firewall rules for TCP and UDP port 47630." : "")
                    + "\n\nTurn sharing on for this copy?\n" + exe, "Turn on sharing"))
                {
                    RefreshThisPc();
                    return;
                }
            }
            string error = "";
            bool previous = Ctx.Settings.Sharing;
            Ctx.Settings.Sharing = want;
            try { Ctx.Settings.Save(); }
            catch (Exception ex)
            {
                error = "Could not save the sharing preference. " + ex.Message;
                if (want) { Ctx.Settings.Sharing = previous; Finish(error, true); return; }
                // On disable, still revoke the local sign-in entry and stop the agent.
            }
            SetWorking(want ? "Turning sharing on…" : "Turning sharing off…");
            bool started = false;
            Ctx.RunInBackground("Changing sharing", () =>
            {
                if (!want) PairingWindow.Close(folder);
                string detail;
                bool ok = ShareAgentControl.Sync(want, exe, Release.Version, out detail, want);
                if (!ok) error = (error + " " + detail).Trim();
                if (want)
                {
                    started = ok;
                    if (!started)
                    {
                        if (!ShareAgentControl.Sync(false, exe, Release.Version, out detail)) error += " " + detail;
                    }
                    else if (admin && SharePolicy.BlockReason() == null && !ShareFirewall.Exists(Ctx.System))
                        error = ShareFirewall.Allow(Ctx.System, exe) ?? "";
                }
                else if (admin && !ShareFirewall.Remove(Ctx.System, exe))
                    error = (error + " Check the remaining rules in Windows Firewall.").Trim();
            }, () =>
            {
                if (want && !started)
                {
                    Ctx.Settings.Sharing = false;
                    try { Ctx.Settings.Save(); }
                    catch (Exception ex) { error += " Could not save the off preference. " + ex.Message; }
                }
                if (!string.IsNullOrEmpty(error)) Finish((started ? "Sharing is enabled. " : "") + error, true);
                else Finish(want ? "Sharing is enabled and starts at sign-in." : "Sharing is off and removed from sign-in.", false);
            }, ex => Finish("Check the sharing status. " + ex.Message, true));
        }

        void ChangeFirewall(bool allow)
        {
            if (Ctx.IsDemo || !Ctx.IsElevated || syncing || Ctx.UpdatePending) return;
            string exe = NotificationPanel.AppExePath, error = null;
            SetWorking("Updating Windows Firewall…");
            Ctx.RunInBackground("Updating sharing rules", () =>
            {
                if (allow)
                {
                    SharePolicy.RequireNetwork();
                    if (!SharePolicy.SavedConsent(exe)) throw new InvalidOperationException("Turn on sharing for this copy first.");
                    error = ShareFirewall.Allow(Ctx.System, exe);
                }
                else if (!ShareFirewall.Remove(Ctx.System, exe)) error = "Check the remaining rules in Windows Firewall.";
            }, () => Finish(error ?? (allow ? "Added the sharing rules." : "Removed this copy's sharing rules."), error != null),
                ex => Finish(ex.Message, true));
        }

        // ------------------------------------------------------------------ pairing (this PC shows the code)

        void PairNew()
        {
            if (Ctx.IsDemo || syncing || Ctx.UpdatePending) return;
            PairingState state;
            try { state = NewCode(); }
            catch (Exception ex) { Ctx.SetStatus("Could not make a pairing code: " + ex.Message, true); return; }
            ShowCodeDialog(state);
            RenderPaired();
        }

        PairingState NewCode()
        {
            SharePolicy.RequireNetwork();
            var status = ShareAgentStatus.Read();
            if (!Ctx.Settings.Sharing || !SharePolicy.SavedConsent(NotificationPanel.AppExePath)
                || !ShareAgentControl.IsRunning() || status == null || status.State != "listening"
                || !status.Current(NotificationPanel.AppExePath, Release.Version, DateTime.Now))
                throw new InvalidOperationException("Sharing is not ready. Check status and try again once the service is listening.");
            return PairingWindow.Open(folder, DateTime.UtcNow);
        }

        void ShowCodeDialog(PairingState first)
        {
            PairingState state = first;
            Window w = DialogHelpers.Create(Ctx, "Pair a new PC", 540, 400);
            var panel = new StackPanel { Margin = new Thickness(24, 22, 24, 20) };
            panel.Children.Add(Ui.Heading("Pair a new PC"));
            var how = Ui.Para("On your trusted PC, open Other PCs and press Search network. Find " + Environment.MachineName + ", press Pair and type this code. Keep the code private.");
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
                try { state = NewCode(); done = false; close.Content = "Close"; show(); }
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
            try { w.ShowDialog(); }
            finally { timer.Stop(); PairingWindow.Close(folder); }
        }

        // ------------------------------------------------------------------ pairing (the other PC shows the code)

        void PairWith(ShareFound f)
        {
            if (Ctx.IsDemo) return;
            string code = DialogHelpers.Prompt(Ctx, "Pair with " + f.Name, "On " + f.Name + ", open Tweak Bench > Other PCs and press Pair a new PC. Type the 6-digit code it shows. When sharing is on here, that PC can also read your settings.", "", "Pair");
            if (code == null) return;
            DoPair(f.Address, code, f.Name);
        }

        void ConnectByAddress()
        {
            if (Ctx.IsDemo) return;
            string host = DialogHelpers.Prompt(Ctx, "Connect by address", "Type the other PC's name or IP address, for example 192.168.1.20. Sharing must be on there.", "", "Next");
            if (host == null) return;
            string code = DialogHelpers.Prompt(Ctx, "Pair with " + host, "On " + host + ", open Tweak Bench > Other PCs and press Pair a new PC. Type the 6-digit code it shows. When sharing is on here, that PC can also read your settings.", "", "Pair");
            if (code == null) return;
            DoPair(host, code, host);
        }

        void DoPair(string host, string code, string name)
        {
            SharePeer peer = null;
            Ctx.RunInBackground("Pairing with " + name, () => peer = Client().Pair(SharePolicy.LocalAddress(host), code, name), () =>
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
                try
                {
                    SharePolicy.RequireNetwork();
                    list = Client().Discover(1500).Where(f => SharePolicy.IsLocalPeer(System.Net.IPAddress.Parse(f.Address))).ToList();
                    SharePolicy.RequireNetwork();
                }
                catch (Exception ex) { error = ex.Message; }
                Ctx.OnUi(() =>
                {
                    searching = false;
                    searchButton.IsEnabled = true;
                    searchedAt = DateTime.Now;
                    found = error == null ? list : new List<ShareFound>();
                    searchText.Text = error != null ? "The search did not work: " + error : "";
                    RenderPaired();
                    if (error == null) RenderFound();
                    else foundPanel.Children.Clear();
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
                    : "No other PCs answered. Turn on sharing on the other PC, then press Search network. If it still does not show, use Connect by address.";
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
            if (Ctx.IsDemo) return;
            if (!Ui.Confirm(Ctx.Window, "Unpair " + peer.Name + "?\n\nThe two PCs stop seeing each other's settings. If " + peer.Name + " is on, it forgets this PC too. Nothing else changes.")) return;
            ShareFound live = found.FirstOrDefault(f => f.Id == peer.Id);
            string host = live != null ? live.Address : peer.Address;
            bool told = false;
            Ctx.RunInBackground("Unpairing " + peer.Name, () =>
            {
                string address = null;
                try { address = SharePolicy.LocalAddress(host); }
                catch (Exception) { } // Offline or untrusted network: still forget the pairing locally.
                told = Client().Unpair(peer, address);
            }, () =>
            {
                Ctx.SetStatus("Unpaired " + peer.Name + "." + (told ? "" : " The other PC did not confirm. Unpair there too."), false);
                if (comparison != null && comparison.Theirs != null && comparison.Theirs.Id == peer.Id) { comparison = null; comparePanel.Children.Clear(); }
                RenderPaired();
                RenderFound();
            });
        }

        // ------------------------------------------------------------------ comparing

        void Compare(SharePeer peer)
        {
            if (Ctx.IsDemo) return;
            ShareFound live = found.FirstOrDefault(f => f.Id == peer.Id);
            string host = live != null ? live.Address : peer.Address;
            if (string.IsNullOrEmpty(host)) { Ui.Info(Ctx.Window, peer.Name + " has no known address yet. Press Search network with sharing on there."); return; }
            ShareComparison result = null;
            Engine engine = Ctx.Engine;
            Ctx.RunInBackground("Reading settings from " + peer.Name, () =>
            {
                ShareSnapshot snap = Client().Fetch(peer, SharePolicy.LocalAddress(host));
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
            RenderThisPc(true, true, new ShareAgentStatus { State = "listening", LastAskedBy = "LAPTOP", LastAskedText = NetMonitorLog.Stamp(DateTime.Now.AddMinutes(-12)) }, null, true);
            string demoId = "0123456789abcdef0123456789abcdef";
            peers = new List<SharePeer>
            {
                new SharePeer { Id = demoId, Name = "STUDIO-PC", Address = "192.168.1.20", PairedUtc = DateTime.UtcNow.AddDays(-3).ToString("o", CultureInfo.InvariantCulture), LastSeenUtc = DateTime.UtcNow.AddMinutes(-2).ToString("o", CultureInfo.InvariantCulture) },
            };
            found = new List<ShareFound>
            {
                new ShareFound { Id = demoId, Name = "STUDIO-PC", Address = "192.168.1.20", Version = "1.20.0" },
                new ShareFound { Id = "fedcba9876543210fedcba9876543210", Name = "LIVING-ROOM", Address = "192.168.1.41", Version = "1.20.0", Pairing = true },
            };
            RenderPaired();
            RenderFound();
            Engine engine = Ctx.Engine;
            ShareSnapshot snap = ShareSnapshots.Demo(Catalog.All, tw => engine.Status(tw).State);
            ShowComparison(ShareCompare.Compare(snap, Catalog.Find, tw => engine.Status(tw)));
        }
    }
}
