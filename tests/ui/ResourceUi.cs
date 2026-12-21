using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using TweakBench.App;
using TweakBench.Core;
using TweakBench.Tools;

// tests\ResourceUi.ps1. No Window.Show, sampling, process actions, or recorder.
public static class ResourceUi
{
    const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    const string Up = "\u2191", Down = "\u2193";

    static void Check(bool pass, string label)
    {
        if (!pass) throw new Exception("Resource UI check failed: " + label);
    }

    static T Field<T>(ResourcesPage page, string name)
    {
        return (T)typeof(ResourcesPage).GetField(name, Private).GetValue(page);
    }

    static IEnumerable<T> Find<T>(DependencyObject root) where T : DependencyObject
    {
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
        {
            if (child is T) yield return (T)child;
            foreach (var item in Find<T>(child)) yield return item;
        }
    }

    static Button[] Headers(DependencyObject scope)
    {
        var buttons = Find<Button>(scope).Where(b => AutomationProperties.GetName(b).StartsWith("Sort by ")).OrderBy(Grid.GetColumn).ToArray();
        Check(buttons.Length == 6 && buttons.All(b => b.IsTabStop && b.Focusable && b.IsEnabled), "six accessible headers");
        return buttons;
    }

    static void Click(Button button) { button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); }

    static void Order(DependencyObject scope, string expected)
    {
        var wanted = expected.Split(',');
        var names = Find<TextBlock>(scope).Select(t => t.Text).Where(wanted.Contains);
        string actual = string.Join(",", names);
        Check(actual == expected, "expected " + expected + ", saw " + actual);
    }

    static void Layout(AppWindow host, Button[] headers, int width, string images)
    {
        var shell = (FrameworkElement)host.Window.Content;
        shell.Measure(new Size(width, 840));
        shell.Arrange(new Rect(0, 0, width, 840));
        shell.UpdateLayout();
        shell.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle, new Action(delegate { }));
        shell.UpdateLayout();
        foreach (var button in headers)
        {
            var right = button.TranslatePoint(new Point(button.ActualWidth, 0), shell).X;
            Check(button.ActualWidth > 0 && right <= width, "visible heading at " + width + ": " + button.Content);
        }
        var end = Find<Button>(Field<StackPanel>(host.Pages.OfType<ResourcesPage>().Single(), "rows")).First(b => Equals(b.Content, "End"));
        Check(!end.IsEnabled && end.ActualWidth > 0 && end.TranslatePoint(new Point(end.ActualWidth, 0), shell).X <= width - 40,
            "demo End is disabled and fits at " + width);
        if (string.IsNullOrEmpty(images)) return;
        Directory.CreateDirectory(images);
        var bitmap = new RenderTargetBitmap(width, 840, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(shell);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using (var stream = File.Create(Path.Combine(images, "resources-" + width + ".png"))) encoder.Save(stream);
    }

    public static string Run(string images)
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("TWEAKBENCH_DATA")) || File.Exists(Paths.SettingsFile))
            throw new InvalidOperationException("Use a new isolated data folder.");
        var host = new AppWindow(MemorySystem.Demo(), new AppSettings { Theme = "dark", CheckForUpdates = false }, true) { SkipAutoRefresh = true };
        try
        {
            host.Navigate("resources");
            var page = host.Pages.OfType<ResourcesPage>().Single();
            var now = Field<StackPanel>(page, "nowHost");
            var rows = Field<StackPanel>(page, "rows");
            var box = Field<ComboBox>(page, "sortBox");
            var headers = Headers(now);
            Layout(host, headers, 1280, images);
            Check(box.SelectedIndex == 1 && headers[1].Content.ToString().Contains(Down), "processor high to low by default");
            var pause = Field<Button>(page, "pauseButton");
            Click(pause);
            Click(Find<Button>(rows).First(b => Equals(b.Content, "Details")));
            Click(headers[4]);
            Check(Field<bool>(page, "paused") && Find<Button>(rows).Any(b => Equals(b.Content, "Hide")), "sorting keeps pause and expanded details");
            Click(Find<Button>(rows).Single(b => Equals(b.Content, "Hide")));
            Click(pause);
            Theme.Apply(host.Window.Resources, "light");
            Layout(host, headers, 980, images);

            // Use mixed case, decimal percentages, and memory spanning MB and GB.
            var sample = new ResourceSample { HasCpu = true, Time = DateTime.Now };
            sample.Apps.Add(new AppUse { Name = "Bravo", Key = "b", Cpu = 10.4, Gpu = 0, Memory = 4096L << 20, GpuMemory = 2500L << 20, NetDown = 2, NetUp = 0.5 });
            sample.Apps.Add(new AppUse { Name = "zulu", Key = "z", Cpu = 2.1, Gpu = 10, Memory = 16000L << 20, GpuMemory = 1L << 20, NetDown = 90, NetUp = 4 });
            sample.Apps.Add(new AppUse { Name = "alpha", Key = "a", Cpu = 2.2, Gpu = 40, Memory = 900L << 20, GpuMemory = 2L << 20, NetDown = 0.1, NetUp = 7 });
            sample.Apps.Add(new AppUse { Name = "Delta", Key = "d", Cpu = 40.9, Gpu = 2, Memory = 512L << 20, GpuMemory = 12L << 20, NetDown = 0, NetUp = 0 });
            typeof(ResourcesPage).GetField("sample", Private).SetValue(page, sample);
            Action refresh = () => typeof(ResourcesPage).GetMethod("RenderNow", Private).Invoke(page, null);
            refresh();
            string[] orders = { "alpha,Bravo,Delta,zulu", "Delta,Bravo,alpha,zulu", "alpha,zulu,Delta,Bravo", "zulu,Bravo,alpha,Delta", "Bravo,Delta,alpha,zulu", "zulu,alpha,Bravo,Delta" };
            for (int i = 0; i < headers.Length; i++)
            {
                Click(headers[i]);
                Order(rows, orders[i]);
                Check(box.SelectedIndex == i && headers[i].Content.ToString().Contains(i == 0 ? Up : Down), "selected column " + i);
                Check(headers.Count(b => AutomationProperties.GetName(b).Contains("currently")) == 1, "single active accessible column");
                Click(headers[i]);
                Order(rows, string.Join(",", orders[i].Split(',').Reverse()));
                Check(headers[i].Content.ToString().Contains(i == 0 ? Down : Up), "reversed column " + i);
                Check(box.SelectionBoxItem.ToString().Contains(i == 0 ? Down : Up), "reversed dropdown direction " + i);
            }
            Click(headers[4]); Click(headers[4]);
            sample.Apps[0].GpuMemory = 0;
            refresh();
            Order(rows, "Bravo,zulu,alpha,Delta");
            Check(Headers(now).SequenceEqual(headers), "sampling preserves header focus targets");
            box.SelectedIndex = 2;
            Order(rows, orders[2]);
            Check(headers[2].Content.ToString().Contains(Down), "dropdown updates headings");
            using (var source = new HwndSource(new HwndSourceParameters("Key test") { WindowStyle = 0 }))
                headers[2].RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.Enter) { RoutedEvent = Keyboard.KeyDownEvent });
            Order(rows, "Bravo,Delta,zulu,alpha");

            var record = new ResourceRecord { Time = sample.Time };
            foreach (var a in sample.Apps)
                record.Apps.Add(new AppRecord { Name = a.Name, Key = a.Key, Cpu = a.Cpu, Gpu = a.Gpu, MemMb = a.Memory >> 20, VramMb = a.GpuMemory >> 20 });
            // Add the highest number first to catch lists taking 25 before sorting.
            for (int i = 21; i >= 0; i--) sample.Apps.Add(new AppUse { Name = "Test " + i, Key = "test" + i, Gpu = 50 + i });
            refresh();
            Check(rows.Children.OfType<Border>().Count() == 25 && !Find<TextBlock>(rows).Any(t => t.Text == "Test 21"), "sort before limiting to 25");
            var all = Field<CheckBox>(page, "allBox");
            all.IsChecked = true;
            all.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
            Check(rows.Children.OfType<Border>().Count() == 26 && Find<TextBlock>(rows).Last(t => t.Text.StartsWith("Test ")).Text == "Test 21", "show every app retains sort");

            page.SelectTab(true);
            var detail = Field<StackPanel>(page, "detailHost");
            Action pick = () => typeof(ResourcesPage).GetMethod("ShowMoment", Private).Invoke(page, new object[] { record, null });
            pick();
            Click(Headers(detail)[3]);
            Order(detail, orders[3]);
            Click(Headers(detail)[3]);
            pick();
            Order(detail, "Delta,alpha,Bravo,zulu");
            Check(!host.Window.IsVisible, "no window shown");
            return "Resource UI passed: six headers in both directions, dropdown, Enter, refresh, pause, details, 25/all, Timeline and 1280/980 layouts.";
        }
        finally { host.ForceClose(); }
    }
}
