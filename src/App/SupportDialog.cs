using System;
using System.Windows;
using System.Windows.Controls;
using TweakBench.Tools;

namespace TweakBench.App
{
    /// <summary>Local guidance and a deliberately small, previewable support summary. No automatic submission.</summary>
    internal static class SupportDialog
    {
        public static void Show(UiContext ctx)
        {
            var window = DialogHelpers.Create(ctx, "Safety, privacy and support", 650, 730, true);
            var summary = SupportSummary.Create(new Version(Release.Version), ctx.System.Build, ctx.IsElevated,
                !ctx.IsDemo && UpdateBanner.RunningInstalledCopy());
            var copied = Ui.Para("", "Muted", 12);
            copied.Visibility = Visibility.Collapsed;
            Action<string, string> copy = (value, label) =>
            {
                copied.Visibility = Visibility.Visible;
                if (ctx.IsDemo) { copied.Text = "Clipboard access is off in this demo."; return; }
                try
                {
                    Clipboard.SetText(value);
                    copied.Text = label + " copied. Nothing was sent.";
                }
                catch (System.Runtime.InteropServices.COMException)
                {
                    copied.Text = "The clipboard is busy. Try again or select the text and press Ctrl+C.";
                }
            };

            var actions = new WrapPanel();
            var details = Ui.Button("Copy summary", () => copy(summary, "Summary"), "Primary");
            var link = Ui.Button("Copy issue tracker link", () => copy(SupportSummary.Issues, "Link"), "Ghost");
            details.Margin = new Thickness(0, 0, 8, 4);
            actions.Children.Add(details);
            actions.Children.Add(link);
            var close = Ui.Button("Close", () => window.Close(), "Ghost");
            close.IsCancel = true;
            close.HorizontalAlignment = HorizontalAlignment.Right;

            var content = Ui.Stack(12,
                Ui.Heading("Before you make a change", "H1"),
                Ui.Para("Start with your own settings. Use Run as administrator for changes that affect the whole PC. Review the list and create a restore point if available.", "Text"),
                Ui.Note("History can undo recorded tweaks. Removing apps, permanently deleting files and running repair tools have separate effects that History cannot reverse.", "Warn"),
                Ui.Heading("What stays on this PC"),
                Ui.Para("Settings, profiles and tweak history stay in your local Tweak Bench folder. Optional recording and network monitoring can keep app names and activity in local logs, even with the window closed. Turn them off on their respective pages. Review exported files before sharing.", "Text"),
                Ui.Heading("When Tweak Bench connects"),
                Ui.Para("Installed copies check GitHub for updates at startup unless you switch that off in Settings. App installation and updates contact package sources. Network tests and the optional drop monitor contact external services. Stress tests can use hundreds of MB. Optional sharing in Other PCs answers paired PCs on your local network.", "Text"),
                Ui.Heading("Report a problem"),
                Ui.Para("GitHub issues are public. Describe the steps, what you expected and what happened. Leave out names, file paths, screenshots with private information and raw logs. The summary below is optional.", "Text"),
                Selectable(summary), Selectable(SupportSummary.Issues),
                actions, copied, close);
            content.Margin = new Thickness(26, 22, 26, 22);
            window.Content = new ScrollViewer { Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            window.ShowDialog();
        }

        static TextBox Selectable(string value)
        {
            return new TextBox
            {
                Text = value, IsReadOnly = true, TextWrapping = TextWrapping.Wrap,
                FontFamily = Ui.MonoFont, FontSize = 13, Padding = new Thickness(9, 6, 9, 6)
            };
        }
    }
}
