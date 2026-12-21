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
            updateButton = Ui.Button("Update now", UpdateNow, "Primary", "Download the new version and install it. Tweak Bench closes and opens again by itself.");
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
                    ctx.OnUi(() => Show(found));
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
            working = on;
            updateButton.IsEnabled = !on;
            laterButton.IsEnabled = !on;
        }

        void UpdateNow()
        {
            if (offer == null || working || refuseWhileBusy("updating")) return;
            UpdateOffer target = offer;
            SetWorking(true);
            text.Text = "Downloading Tweak Bench " + target.Version + "…";
            Task.Run(() =>
            {
                string setup;
                try { setup = SelfUpdate.Download(target, WorkFolder); }
                catch (Exception ex) { AppLog.Error("Update download failed", ex); ctx.OnUi(() => Failed("The download did not work: " + ex.Message)); return; }
                // The network monitor runs from this exe without a window, so the installer could not close it: stop it now.
                // The new version starts it again when it opens (the setting is unchanged).
                bool monitorStopped = NetMonitorControl.Quit(5000);
                if (!monitorStopped) AppLog.Warn("Update: the network monitor did not stop within 5 seconds.");
                if (!ResourceRecorderControl.Quit(5000)) AppLog.Warn("Update: the resource recorder did not stop within 5 seconds.");
                if (!ShareAgentControl.Quit(5000)) AppLog.Warn("Update: sharing did not stop within 5 seconds.");
                ctx.OnUi(() => Finish(target, setup));
            });
        }

        void Finish(UpdateOffer target, string setup)
        {
            text.Text = "Installing Tweak Bench " + target.Version + ". Tweak Bench closes now and opens again when it is done.";
            try
            {
                leave(() =>
                {
                    Directory.CreateDirectory(Paths.Logs);
                    try { File.Delete(ResultFile); } catch (Exception) { }
                    string script = Path.Combine(WorkFolder, "finish-update.ps1");
                    File.WriteAllText(script, SelfUpdate.BuildScript(Process.GetCurrentProcess().Id, setup, NotificationPanel.AppExePath, target.Version, ResultFile, InstallLog), new System.Text.UTF8Encoding(true));
                    var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"),
                        "-NoProfile -NonInteractive -ExecutionPolicy Bypass -WindowStyle Hidden -File \"" + script + "\"")
                    { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = WorkFolder };
                    using (Process.Start(psi)) { }
                    AppLog.Info("Update: closing to install " + target.Version + " silently.");
                });
            }
            catch (Exception ex)
            {
                AppLog.Error("Update could not start", ex);
                NetworkHealthPage.EnsureOnStart(ctx);
                ResourcesPage.EnsureOnStart(ctx);
                SharePage.EnsureOnStart(ctx);
                Failed("The update could not start: " + ex.Message);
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
