using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using TweakBench.Core;
using TweakBench.Notify;
using TweakBench.Tools;

namespace TweakBench.App
{
    /// <summary>
    /// "Tweak Bench X is available" under the window's other banners. When Tweak Bench opens (an installed copy, with the setting on),
    /// it asks GitHub in the background whether a newer installer exists. Update now downloads it, closes Tweak Bench, runs the
    /// installer silently and opens Tweak Bench again. Copies run from a build folder never check or update.
    /// </summary>
    public sealed class UpdateBanner
    {
        public readonly Border Root;
        readonly UiContext ctx;
        readonly Func<string, bool> refuseWhileBusy;
        readonly Action<Action> leave;
        readonly TextBlock text;
        readonly Button updateButton, laterButton;
        UpdateOffer offer;
        bool working;
        IDisposable downloadBusy;

        static string WorkFolder { get { return Path.Combine(Paths.AppFolder, "updates"); } }
        static string ResultFile { get { return Path.Combine(Paths.Logs, "update-result.txt"); } }
        static string InstallLog { get { return Path.Combine(Paths.Logs, "update-install.log"); } }

        /// <param name="refuseWhileBusy">Tells the user to wait and returns true while Tweak Bench is busy.</param>
        /// <param name="leave">Saves everything, runs the action (which starts the finisher; it may throw) and closes the window.</param>
        public UpdateBanner(UiContext ctx, double gutter, Func<string, bool> refuseWhileBusy, Action<Action> leave)
        {
            this.ctx = ctx;
            this.refuseWhileBusy = refuseWhileBusy;
            this.leave = leave;
            Root = new Border { Padding = new Thickness(gutter, 10, gutter, 10), Visibility = Visibility.Collapsed };
            Ui.Ref(Root, Border.BackgroundProperty, "InfoBg");
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var icon = Ui.Glyph(Icons.Info, 16, "Info");
            icon.Margin = new Thickness(0, 0, 12, 0);
            grid.Children.Add(icon);
            text = Ui.Para("", "Text", 13);
            text.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(text, 1);
            grid.Children.Add(text);
            updateButton = Ui.Button("Update now", UpdateNow, "Primary", "Download and verify the installer, then close Tweak Bench, update and reopen it.");
            updateButton.Margin = new Thickness(16, 0, 0, 0);
            updateButton.Padding = new Thickness(14, 5, 14, 5);
            Grid.SetColumn(updateButton, 2);
            grid.Children.Add(updateButton);
            laterButton = Ui.Button("Not now", () => Root.Visibility = Visibility.Collapsed, "Ghost", "Hide this until Tweak Bench opens again");
            laterButton.Margin = new Thickness(8, 0, 0, 0);
            laterButton.Padding = new Thickness(12, 5, 12, 5);
            Grid.SetColumn(laterButton, 3);
            grid.Children.Add(laterButton);
            Root.Child = grid;
        }

        /// <summary>True when this exe is the installed copy (so the installer replaces this very program).</summary>
        public static bool RunningInstalledCopy()
        {
            return Scope != UpdateScope.None;
        }

        static UpdateScope Scope { get { return SelfUpdate.InstalledScope(Path.GetDirectoryName(NotificationPanel.AppExePath)); } }

        /// <summary>Called once at start: reports how the last update went, then checks for a newer version in the background.</summary>
        public void Start()
        {
            if (ctx.IsDemo) return;
            ReportLastUpdate();
            if (!ctx.Settings.CheckForUpdates) return;
            Task.Run(() =>
            {
                try
                {
                    if (!RunningInstalledCopy()) return;
                    UpdateOffer found = SelfUpdate.FindNewer(Release.Version);
                    if (found == null) { AppLog.Info("Update check: " + Release.Version + " is the latest."); return; }
                    AppLog.Info("Update check: " + found.Version + " is available (" + found.InstallerUrl + ").");
                    ctx.OnUi(() => { if (ctx.Settings.CheckForUpdates) Show(found); });
                }
                catch (Exception ex) { AppLog.Info("Update check skipped: " + ex.Message); }
            });
        }

        void ReportLastUpdate()
        {
            try
            {
                string file = ResultFile;
                if (!File.Exists(file) || (File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0) return;
                string content;
                using (var input = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read))
                using (var reader = new StreamReader(input))
                    content = input.Length <= 256 ? reader.ReadToEnd() : "invalid";
                File.Delete(file);
                bool failed;
                string message = SelfUpdate.DescribeResult(content, Release.Version, InstallLog, out failed);
                if (message == null) return;
                if (failed) AppLog.Warn(message); else AppLog.Info(message);
                ctx.SetStatus(message, failed);
            }
            catch (Exception ex) { AppLog.Warn("The last update's result could not be read: " + ex.Message); }
        }

        void Show(UpdateOffer found)
        {
            offer = found;
            text.Text = "Tweak Bench " + found.Version + " is available. You have " + Release.Version +
                ". The download is checked against its GitHub release. Publisher identity is not verified.";
            SetWorking(false);
            Root.Visibility = Visibility.Visible;
        }

        void SetWorking(bool on)
        {
            ctx.UpdatePending = working = on;
            updateButton.IsEnabled = !on;
            laterButton.IsEnabled = !on;
        }

        string Blocker(UpdateScope expected)
        {
            if (ctx.IsBusy || !ctx.Window.IsEnabled || ctx.Window.OwnedWindows.Count != 0)
                return "Finish any active work and close open dialogs before trying the update again.";
            if (expected == UpdateScope.Ambiguous)
                return "Both installation types point to this folder. Check the Tweak Bench installations in Windows Settings before updating.";
            if (expected == UpdateScope.None || expected != Scope)
                return "The installation could not be confirmed. Reopen the installed copy of Tweak Bench and try again.";
            if (!string.IsNullOrEmpty(ctx.Engine.WrongUserReason) || !LensCleanup.SameSessionUser())
                return "Reopen Tweak Bench as the signed-in Windows user to update. Decline any startup request for administrator rights.";

            // Include enabled controls while their workers are starting. Never quit or restart
            // any of them on the user's behalf, even if the update subsequently fails.
            return SelfUpdate.UpdateBlocker(
                ctx.Settings.NetworkMonitor || NetMonitorControl.IsRunning(),
                ctx.Settings.ResourceRecorder || ResourceRecorderControl.IsRunning(),
                ctx.Settings.Sharing || ShareAgentControl.IsRunning(),
                (ctx.Settings.MoveNotifications && ctx.Settings.NotificationSpot != null) || NotificationHelper.IsRunning(),
                SelfUpdate.OtherProcessRunning);
        }

        void UpdateNow()
        {
            if (offer == null || working || refuseWhileBusy("updating")) return;
            UpdateScope scope = Scope;
            string block = Blocker(scope);
            if (block != null) { Failed(block); return; }
            if (scope == UpdateScope.AllUsers && !Ui.Confirm(ctx.Window,
                "Update Tweak Bench for all users? Tweak Bench saves your choices and closes. Windows will ask for administrator approval for the installer.\n\n" +
                "The installer and its checksum come from the same GitHub release account. This check cannot verify the publisher. Continue only if you trust the source.")) return;
            UpdateOffer target = offer;
            SetWorking(true);
            downloadBusy = ctx.BeginBusy("Checking the update");
            text.Text = "Downloading and verifying Tweak Bench " + target.Version + "…";
            Task.Run(() =>
            {
                string setup;
                try { setup = SelfUpdate.Download(target, WorkFolder); }
                catch (Exception ex)
                {
                    AppLog.Error("Update download failed", ex);
                    ctx.OnUi(() => { downloadBusy.Dispose(); Failed("Update canceled. " + ex.Message); });
                    return;
                }
                ctx.OnUi(() => Prepare(target, setup, scope));
            });
        }

        void Prepare(UpdateOffer target, string setup, UpdateScope scope)
        {
            downloadBusy.Dispose();
            try
            {
                // A task may have started during the download. Check before saving, then
                // again in the handoff after pending edits have reached disk.
                string block = Blocker(scope);
                if (block != null) { SelfUpdate.TryDelete(setup); Failed(block); return; }
                text.Text = "Verified. Tweak Bench will close and reopen after the update.";
                leave(() =>
                {
                    string afterSave = Blocker(scope);
                    if (afterSave != null) throw new InvalidOperationException(afterSave);
                    Directory.CreateDirectory(Paths.Logs);
                    try { File.Delete(ResultFile); } catch (Exception) { }
                    string script;
                    using (var self = Process.GetCurrentProcess())
                        script = SelfUpdate.BuildScript(self.Id, setup, NotificationPanel.AppExePath, target, ResultFile, InstallLog, scope == UpdateScope.AllUsers);
                    string shell = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
                    string args = "-NoProfile -NonInteractive -WindowStyle Hidden -Command \"" + script + "\"";
                    // Only the installer can request elevation. The script refuses elevated
                    // execution in both modes and never runs from a temporary script file.
                    if (ctx.IsElevated)
                    {
                        string reason;
                        if (!NormalRights.Start(shell, args, out reason))
                            throw new InvalidOperationException("Reopen as the signed-in user, decline administrator rights at startup and retry. " + reason);
                    }
                    else
                    {
                        using (var child = Process.Start(new ProcessStartInfo(shell, args)
                        { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Environment.SystemDirectory }))
                            if (child == null) throw new InvalidOperationException("Windows did not start the update helper.");
                    }
                    AppLog.Info("Update: closing to install " + target.Version + " silently.");
                });
            }
            catch (Exception ex)
            {
                AppLog.Error("Update could not start", ex);
                SelfUpdate.TryDelete(setup);
                Failed("The update could not start. " + ex.Message);
            }
        }

        void Failed(string message)
        {
            text.Text = message;
            SetWorking(false);
            ctx.SetStatus(message, true);
        }
    }
}
