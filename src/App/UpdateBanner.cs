using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using TweakBench.Core;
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

        static string WorkFolder { get { return Path.Combine(Path.GetTempPath(), "Tweak Bench update"); } }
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
            return SelfUpdate.IsInstalledFolder(Path.GetDirectoryName(NotificationPanel.AppExePath), SelfUpdate.InstallLocation());
        }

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
                if (!File.Exists(file)) return;
                string content = File.ReadAllText(file);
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
            text.Text = "Tweak Bench " + found.Version + " is available. You have " + Release.Version + ".";
            SetWorking(false);
            Root.Visibility = Visibility.Visible;
        }

        void SetWorking(bool on)
        {
            ctx.UpdatePending = working = on;
            updateButton.IsEnabled = !on;
            laterButton.IsEnabled = !on;
        }

        void UpdateNow()
        {
            if (offer == null || working || refuseWhileBusy("updating")) return;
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
                ctx.OnUi(() => Prepare(target, setup));
            });
        }

        void Prepare(UpdateOffer target, string setup)
        {
            downloadBusy.Dispose();
            // A long operation may have started while the file was downloading.
            if (ctx.IsBusy || !ctx.Window.IsEnabled || ctx.Window.OwnedWindows.Count != 0 || !RunningInstalledCopy())
            {
                SelfUpdate.TryDelete(setup);
                Failed("Update canceled. Finish any active work and close open dialogs before trying again.");
                return;
            }
            text.Text = "Verified. Waiting for background recording to finish…";
            ctx.Window.IsEnabled = false;
            Task.Run(() =>
            {
                if (!NetMonitorControl.Quit(5000) || !ResourceRecorderControl.Quit(5000) || !ShareAgentControl.Quit(5000))
                    ctx.OnUi(() => RestoreAfterFailure(setup, "A background monitor or sharing is still running. Try again later."));
                else ctx.OnUi(() => Finish(target, setup));
            });
        }

        void RestoreAfterFailure(string setup, string message)
        {
            ctx.Window.IsEnabled = true;
            SelfUpdate.TryDelete(setup);
            NetworkHealthPage.EnsureOnStart(ctx);
            ResourcesPage.EnsureOnStart(ctx);
            SharePage.EnsureOnStart(ctx);
            Failed(message);
        }

        void Finish(UpdateOffer target, string setup)
        {
            text.Text = "Installing Tweak Bench " + target.Version + ". Tweak Bench closes now and opens again when it is done.";
            try
            {
                if (ctx.IsBusy) throw new InvalidOperationException("Finish the active task and try again.");
                leave(() =>
                {
                    Directory.CreateDirectory(Paths.Logs);
                    try { File.Delete(ResultFile); } catch (Exception) { }
                    // Keep the verification logic in memory. Never execute a writable temporary script.
                    bool allUsers = SelfUpdate.InstalledForAllUsers();
                    string script = SelfUpdate.BuildScript(Process.GetCurrentProcess().Id, setup, NotificationPanel.AppExePath, target, ResultFile, InstallLog, allUsers);
                    string shell = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
                    string args = "-NoProfile -NonInteractive -WindowStyle Hidden -Command \"" + script + "\"";
                    if (allUsers)
                    {
                        // Installed for all users: the installer needs administrator rights (one Windows prompt).
                        try
                        {
                            using (Process.Start(new ProcessStartInfo(shell, args)
                            { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden, WorkingDirectory = Environment.SystemDirectory })) { }
                        }
                        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223)
                        {
                            throw new InvalidOperationException("Tweak Bench is installed for all users, so updating it needs administrator approval, and Windows' prompt was declined.");
                        }
                    }
                    else if (ctx.IsElevated)
                    {
                        string reason;
                        if (!NormalRights.Start(shell, args, out reason))
                            throw new InvalidOperationException("Reopen with standard rights and retry. " + reason);
                    }
                    else
                    {
                        using (Process.Start(new ProcessStartInfo(shell, args)
                        { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Environment.SystemDirectory })) { }
                    }
                    AppLog.Info("Update: closing to install " + target.Version + " silently.");
                });
            }
            catch (Exception ex)
            {
                AppLog.Error("Update could not start", ex);
                RestoreAfterFailure(setup, "The update could not start. " + ex.Message);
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
