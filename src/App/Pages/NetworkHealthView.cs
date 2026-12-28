using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using TweakBench.Tools;

namespace TweakBench.App
{
    public sealed partial class NetworkHealthPage
    {
        readonly StackPanel details = new StackPanel();
        readonly StackPanel top = new StackPanel();
        readonly TextBlock feedback = Ui.Text("", "Muted", false, 14, true);
        readonly TextBlock monitoring = Ui.Text("", "Muted", false, 14, true);
        Button detailedButton, networkSettings;
        internal bool ExpandReportForScreenshot;

        void OpenNetworkSettings()
        {
            if (Ctx.IsDemo) return;
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("ms-settings:network-status") { UseShellExecute = true })?.Dispose(); }
            catch (Exception) { ShowFeedback("To open network settings, go to Start, Settings, then Network & internet."); }
        }
        bool loading;

        static WrapPanel Actions(params FrameworkElement[] items)
        {
            var wrap = new WrapPanel();
            foreach (var item in items)
            {
                item.Margin = new Thickness(0, 4, 10, 4);
                wrap.Children.Add(item);
            }
            return wrap;
        }

        static Border Symbol(string glyph, string color)
        {
            var badge = new Border { Width = 48, Height = 48, CornerRadius = new CornerRadius(24), Child = Ui.Glyph(glyph, 23, color),
                VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 0, 15, 0) };
            ((TextBlock)badge.Child).HorizontalAlignment = HorizontalAlignment.Center;
            Ui.Ref(badge, Border.BackgroundProperty, color + "Bg");
            return badge;
        }

        // Make the whole row a keyboard-accessible button. A native Expander's default header doesn't stretch or wrap here.
        static Border Disclosure(string glyph, string title, TextBlock subtitle, FrameworkElement body, bool openInitially = false)
        {
            var arrow = Ui.Glyph("\uE70D", 15, "Muted");
            var header = new DockPanel();
            var icon = Ui.Glyph(glyph, 21, "AccentText");
            icon.Margin = new Thickness(0, 0, 14, 0);
            header.Children.Add(icon);
            arrow.Margin = new Thickness(12, 0, 2, 0);
            DockPanel.SetDock(arrow, Dock.Right);
            header.Children.Add(arrow);
            header.Children.Add(Ui.Stack(3, Ui.Text(title, "Text", true, 16, true), subtitle));
            var button = Ui.Button(header, null, "Ghost");
            button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            button.BorderThickness = new Thickness(1);
            button.Padding = new Thickness(15, 11, 15, 11);
            body.Margin = new Thickness(17, 10, 17, 16);
            body.Visibility = openInitially ? Visibility.Visible : Visibility.Collapsed;
            Action update = () =>
            {
                bool open = body.Visibility == Visibility.Visible;
                arrow.Text = open ? "\uE70E" : "\uE70D";
                AutomationProperties.SetName(button, title + (open ? ", expanded" : ", collapsed"));
                AutomationProperties.SetHelpText(button, subtitle.Text);
            };
            button.Click += (s, e) =>
            {
                body.Visibility = body.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
                update();
            };
            update();
            return Ui.Card(Ui.Stack(10, button, body), new Thickness(0));
        }

        static string Tone(CheckStatus s)
        {
            return s == CheckStatus.Good ? "Good" : s == CheckStatus.Problem ? "Bad" : s == CheckStatus.Warning ? "Warn" : "Info";
        }

        static string StatusIcon(CheckStatus s)
        {
            return s == CheckStatus.Good ? "\uE73E" : s == CheckStatus.Problem ? "\uEA39" : s == CheckStatus.Warning ? "\uE7BA" : "\uE946";
        }

        static Grid Readings(NetworkSummary summary)
        {
            var grid = new Grid();
            int i = 0;
            foreach (var item in summary.Readings)
            {
                grid.ColumnDefinitions.Add(new ColumnDefinition());
                var row = new DockPanel();
                var icon = Ui.Glyph(StatusIcon(item.Status), 15, Tone(item.Status));
                icon.Margin = new Thickness(0, 0, 7, 0);
                row.Children.Add(icon);
                row.Children.Add(Ui.Text(item.Value, "Text", true, 15, true));
                var cell = Ui.Stack(4, Ui.Text(item.Label, "Muted", false, 14, true), row);
                var box = new Border { Child = cell, Padding = new Thickness(13, 9, 10, 10), CornerRadius = new CornerRadius(7),
                    Margin = new Thickness(i == 0 ? 0 : 8, 0, 0, 0) };
                Ui.Ref(box, Border.BackgroundProperty, "Card2");
                Grid.SetColumn(box, i++);
                grid.Children.Add(box);
            }
            return grid;
        }

        void Render()
        {
            results.Children.Clear();
            details.Children.Clear();
            feedback.Text = "";
            feedback.Visibility = Visibility.Collapsed;
            NetworkSummary summary = report == null ? null : report.Cancelled ? NetworkSummary.Stopped() : report.Network;
            bool busy = running || loading;
            string headline = busy ? (loading ? "Reading your connection history…" : "Checking your connection…")
                : summary != null ? summary.Headline : report != null ? "Your report is ready" : "Is your internet working?";
            string description = busy ? "" : summary != null ? summary.Meaning
                : report != null ? "Open technical details to see the results."
                : "Check whether this computer can get online and open a web page. You’ll see what to try if something goes wrong.";
            var text = new StackPanel();
            if (current != null && !busy)
            {
                var when = Ui.Text(current.Progress, "Muted", false, 14, true);
                when.Margin = new Thickness(0, 0, 0, 3);
                text.Children.Add(when);
            }
            var title = Ui.Text(headline, "Text", true, 24, true);
            text.Children.Add(title);
            if (description.Length > 0)
            {
                var meaning = Ui.Para(description, "Text", 16);
                meaning.Margin = new Thickness(0, 5, 0, 0);
                text.Children.Add(meaning);
            }
            var row = new DockPanel();
            row.Children.Add(busy || summary == null ? Symbol("\uE701", "Info") : Symbol(StatusIcon(summary.Status), Tone(summary.Status)));
            row.Children.Add(text);
            results.Children.Add(row);
            AutomationProperties.SetName(results, headline + ". " + description + (busy || summary == null ? "" : " " + summary.Next));
            if (!busy && summary != null)
            {
                var advice = new Border { Child = Ui.Stack(3, Ui.Text(summary.Status == CheckStatus.Good ? "What to do" : "What to try", "Text", true, 16),
                    Ui.Para(summary.Next, "Text", 16)), CornerRadius = new CornerRadius(8), Padding = new Thickness(14, 10, 14, 12), Margin = new Thickness(0, 15, 0, 0) };
                Ui.Ref(advice, Border.BackgroundProperty, Tone(summary.Status) + "Bg");
                results.Children.Add(advice);
                if (summary.Readings.Count > 0)
                {
                    var readings = Readings(summary);
                    readings.Margin = new Thickness(0, 12, 0, 0);
                    results.Children.Add(readings);
                }
            }
            if (busy) return;
            checkButton.Content = current != null && current.Key == "network check" ? "Check again" : "Check my internet";
            if (report == null)
            {
                var tip = Ui.Para(Ctx.IsDemo ? "This is a demo. No live checks will run." : "About 15 seconds. This check won’t change any settings.", "Muted", 15);
                tip.Margin = new Thickness(0, 12, 0, 0);
                results.Children.Add(tip);
                return;
            }
            if (report.Cancelled) return;
            var more = new StackPanel();
            var tools = Actions(Ui.Button("Copy full report…", Copy, "Ghost"));
            more.Children.Add(tools);
            more.Children.Add(Ui.Para("The full report may include network names, addresses, app activity and notes. Use Copy summary to leave those out.", "Muted", 14));
            var fixes = Guides(report, current.Key == "network check" || current.Key == "detailed network check");
            if (fixes != null) more.Children.Add(fixes);
            if (current.Charts != null)
            {
                chartHost = new StackPanel { Margin = new Thickness(0, 12, 0, 0) };
                current.Charts();
                more.Children.Add(chartHost);
            }
            var checks = new StackPanel();
            DiagnosticsPage.RenderChecks(checks, report);
            more.Children.Add(checks);
            string hint = current.Charts != null ? "See the timeline, app activity and individual interruptions." :
                report.Guides.Count > 0 ? "See individual tests and step-by-step suggestions." : "See the individual tests and the full report.";
            details.Children.Add(Disclosure("\uE9F9", "Technical details", Ui.Para(hint, "Muted", 14), more, Ctx.IsDemo && ExpandReportForScreenshot));
        }

        void BackToResult()
        {
            if (top.IsVisible) top.BringIntoView(new Rect(0, 0, 1, 1));
        }

        void ShowFeedback(string message)
        {
            feedback.Text = message;
            feedback.Visibility = Visibility.Visible;
        }

        void CopyText(string text, string success)
        {
            try { Clipboard.SetText(text); }
            catch (Exception) { ShowFeedback("Windows couldn’t copy the text. Please try again."); Ctx.SetStatus(feedback.Text, true); return; }
            ShowFeedback(success);
            Ctx.SetStatus(success, false);
        }

        void CopySummary()
        {
            if (report == null || report.Cancelled || report.Network == null || running || loading) return;
            CopyText(report.Network.ForSharing(), "Summary copied. It leaves out network names, addresses, apps and notes.");
        }

        void Copy()
        {
            if (report == null || running || loading || !Ui.Confirm(Ctx.Window,
                "This report may include Wi-Fi names, IP addresses, router details, app activity and personal notes. Anyone you share it with can see these details.\n\nCopy the full report to the clipboard?", "Copy full report?")) return;
            CopyText(report.Text("Tweak Bench " + Release.Version + " " + reportTitle), "Full report copied. Review it before sharing.");
        }
    }
}
