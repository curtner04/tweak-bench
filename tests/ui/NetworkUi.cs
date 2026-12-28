using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using TweakBench.App;
using TweakBench.Core;
using TweakBench.Tools;

// tests\NetworkUi.ps1. Made-up readings only; no window is shown and no hardware is read.
public static class NetworkUi
{
    const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    static int passed;

    static void Check(bool pass, string label) { if (!pass) throw new Exception("Network UI check failed: " + label); passed++; }
    static T Field<T>(object page, string name) { return (T)typeof(NetworkHealthPage).GetField(name, Private).GetValue(page); }

    static IEnumerable<T> Find<T>(DependencyObject root) where T : DependencyObject
    {
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
        {
            if (child is T) yield return (T)child;
            foreach (var item in Find<T>(child)) yield return item;
        }
    }

    static FrameworkElement shell;
    static void Layout(double width, double height)
    {
        for (int i = 0; i < 2; i++)
        {
            shell.Measure(new Size(width, height));
            shell.Arrange(new Rect(0, 0, width, height));
            shell.UpdateLayout();
            shell.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle, new Action(delegate { }));
        }
    }

    static void Save(FrameworkElement e, double width, double height, double dpi, string file)
    {
        var bitmap = new RenderTargetBitmap((int)(width * dpi / 96), (int)(height * dpi / 96), dpi, dpi, PixelFormats.Pbgra32);
        bitmap.Render(e);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(bitmap));
        using (var f = File.Create(file)) png.Save(f);
    }

    static Rect Bounds(FrameworkElement e) { return e.TransformToAncestor(shell).TransformBounds(new Rect(0, 0, e.ActualWidth, e.ActualHeight)); }
    static void Click(Button b) { ((IInvokeProvider)new ButtonAutomationPeer(b).GetPattern(PatternInterface.Invoke)).Invoke(); b.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle, new Action(delegate { })); }
    static string Words(DependencyObject root) { return string.Join("\n", Find<TextBlock>(root).Select(t => t.Text)); }

    static Button Opener(NetworkHealthPage page, string name)
    {
        return Find<Button>(page.Root).Single(b => AutomationProperties.GetName(b).StartsWith(name + ", "));
    }

    static void Capture(string images, string name, double w, double h)
    {
        Layout(w, h);
        if (!string.IsNullOrEmpty(images)) Save(shell, w, h, 96, Path.Combine(images, name + ".png"));
    }

    public static void Run(string images)
    {
        if (!string.IsNullOrEmpty(images)) Directory.CreateDirectory(images);
        var host = new AppWindow(MemorySystem.Demo(), new AppSettings { Theme = "dark", CheckForUpdates = false }, true) { SkipAutoRefresh = true };
        try
        {
            host.Navigate("network-health");
            var page = host.Pages.OfType<NetworkHealthPage>().Single();
            shell = (FrameworkElement)host.Window.Content;
            var copy = Field<Button>(page, "copyButton");
            var start = Field<Button>(page, "checkButton");
            var now = DateTime.Now;
            Capture(images, "welcome", 1100, 740);
            Check(!start.IsEnabled && copy.Visibility == Visibility.Collapsed, "no real checks or empty copy in demo");
            Check(AutomationProperties.GetName(Opener(page, "Advanced tests and settings")).EndsWith("collapsed"), "heavy tools folded");
            page.Show(NetworkCheck.Sample(now));
            Capture(images, "weak-wifi", 1100, 790);
            Check(copy.Visibility == Visibility.Visible && start.Content as string == "Check again", "repeat and brief copy");
            Check(AutomationProperties.GetName(Opener(page, "Technical details")).EndsWith("collapsed"), "raw details folded");
            foreach (var theme in new[] { "light", "dark" })
            {
                Theme.Apply(host.Window.Resources, theme);
                Capture(images, "compact-" + theme, 980, 640);
                Check(Bounds(copy).Bottom < 610 && Bounds(start).Right < Bounds(copy).Left, "both actions fit " + theme);
                foreach (var t in Find<TextBlock>(Field<StackPanel>(page, "results")))
                    Check(Bounds(t).Right <= 980 && Bounds(t).Left > 0 && t.ActualHeight > 0, "visible wording " + t.Text);
            }
            var opener = Opener(page, "Technical details");
            Click(opener);
            Layout(980, 640);
            Check(AutomationProperties.GetName(opener).EndsWith("expanded"), "technical details open");
            Click(opener);
            var advanced = Opener(page, "Advanced tests and settings");
            Click(advanced);
            Layout(980, 840);
            Check(!Field<Button>(page, "burstButton").IsEnabled && !Field<Button>(page, "detailedButton").IsEnabled, "demo cannot trigger real traffic");
            Click(advanced);
            var drops = NetMonitorReport.SampleDrops(now);
            var mins = NetworkHealthPage.DemoMinutes(now);
            for (int i = 0; i < 2; i++)
            {
                page.ShowReport(NetworkHealthPage.DemoReport(drops, mins, now.AddDays(-7), now), drops, mins, now.AddDays(-7), now);
                if (i == 0) Capture(images, "interruptions", 1100, 790);
                Click(Opener(page, "Technical details"));
                Layout(980, 640);
                Check(Field<StackPanel>(page, "chartHost").Children.Count > 0, "charts on reopening");
                page.Show(NetworkCheck.Sample(now));
            }
            page.Show(new DiagReport { Cancelled = true });
            Check(copy.Visibility == Visibility.Collapsed && !Find<Button>(page.Root).Any(b => AutomationProperties.GetName(b).StartsWith("Technical details")), "cancel removes prior details and copy");
            Theme.Apply(host.Window.Resources, "light");
            var offline = new NetMeasurements();
            var r = new DiagReport { Started = now };
            r.Checks.AddRange(NetworkCheck.Judge(offline));
            r.Network = NetworkSummary.Check(offline, r);
            page.Show(r);
            Capture(images, "disconnected", 980, 640);
            Check(Field<Button>(page, "networkSettings").Visibility == Visibility.Visible, "offers a way back to Windows settings");
            var m = new NetMeasurements { Path = new NetPath { Up = true, Wireless = true }, Wifi = new WifiInfo { Connected = true, Rssi = -55 },
                Web = "ok", Cloudflare = new PingStats { Sent = 3, Times = { 16, 17, 16 } }, Dns = { new DnsResult { Answered = true, Ms = 16 } } };
            r = new DiagReport { Started = now };
            r.Checks.AddRange(NetworkCheck.Judge(m));
            r.Network = NetworkSummary.Check(m, r);
            page.Show(r);
            Capture(images, "connected", 1200, 850);
            Check(r.Network.Status == CheckStatus.Good, "good sample");
            Check(Field<Button>(page, "networkSettings").Visibility == Visibility.Collapsed, "healthy connection needs no settings change");
            Console.WriteLine("Network UI: " + passed + " checks passed");
        }
        finally { host.ForceClose(); }
    }
}
