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

// tests\BoardUi.ps1. Made-up readings only; no window is shown and no hardware is read.
public static class BoardUi
{
    const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    static int passed;

    static void Check(bool pass, string label) { if (!pass) throw new Exception("Motherboard UI check failed: " + label); passed++; }
    static T Field<T>(object page, string name) { return (T)typeof(MotherboardPage).GetField(name, Private).GetValue(page); }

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

    public static void Run(string images)
    {
        var host = new AppWindow(MemorySystem.Demo(), new AppSettings { Theme = "dark", CheckForUpdates = false }, true) { SkipAutoRefresh = true };
        try
        {
            host.Navigate("motherboard");
            shell = (FrameworkElement)host.Window.Content;
            Layout(1280, 1010);
            var page = host.Pages.OfType<MotherboardPage>().Single();
            var board = Field<BoardDrawing>(page, "drawing");
            var tip = Field<Border>(page, "tip");
            var tries = Field<StackPanel>(page, "tryBody");
            var view = Field<BoardView>(page, "view");
            string readings = BoardMap.Report(view, "x");

            // Screen reader and keyboard.
            Check(board.Slots.Count == 12, "twelve slots");
            foreach (var b in board.Slots.Values)
                Check(b.Focusable && b.IsTabStop && b.IsEnabled && AutomationProperties.GetName(b).StartsWith(((BoardSlotView)b.Tag).Id + ", ") && AutomationProperties.GetHelpText(b).Length > 0, "accessible: " + AutomationProperties.GetName(b));
            Check(AutomationProperties.GetName(board.Slots["PCIEX16_2"]) == "PCIEX16_2, RTX 3070, Installed, 8 lanes", "spoken card name");
            Check(AutomationProperties.GetName(board.Slots["M.2_2"]) == "M.2_2, Shared lanes", "spoken shared socket");
            Check(board.Slots.Values.Select(b => b.TabIndex).Distinct().Count() == 12, "one tab order");

            // The pop-up: every slot, two window sizes, inside the visible page and off its slot.
            var scroll = Field<ScrollViewer>(page, "scroller");
            if (scroll == null) { typeof(MotherboardPage).GetMethod("WatchScrolling", Private).Invoke(page, new object[] { page.Root }); scroll = Field<ScrollViewer>(page, "scroller"); }
            Check(scroll != null, "page scroller");
            foreach (var size in new[] { new Size(1280, 1010), new Size(1280, 840), new Size(980, 640), new Size(2560, 1400) })
            {
                Layout(size.Width, size.Height);
                var room = scroll.TransformToAncestor(shell).TransformBounds(new Rect(0, 0, scroll.ViewportWidth, scroll.ViewportHeight));
                foreach (var b in board.Slots.Values)
                {
                    b.BringIntoView();
                    Layout(size.Width, size.Height);
                    page.PointAt(((BoardSlotView)b.Tag).Id);
                    Layout(size.Width, size.Height);
                    Check(tip.Visibility == Visibility.Visible, "pop-up shows at " + size + ": " + b.Tag);
                    Rect t = Bounds(tip), s = Bounds(b);
                    string where = ((BoardSlotView)b.Tag).Id + " at " + size + ": pop-up " + t + ", slot " + s + ", room " + room;
                    Check(t.Left >= room.Left - 1 && t.Top >= room.Top - 1 && t.Right <= room.Right + 1 && t.Bottom <= room.Bottom + 1, "pop-up inside, " + where);
                    t.Inflate(-1, -1);
                    Check(!t.IntersectsWith(s), "pop-up off its slot, " + where);
                }
                Check(Bounds(board).Right <= room.Right + 1, "the board fits the width at " + size);
            }
            scroll.ScrollToTop();
            Layout(1280, 1010);

            // Escape and a press outside close it.
            page.PointAt("M.2_2");
            Check(Words(tip) == "M.2_2 \u00b7 Empty \u00b7 Shared lanes\nAdding a drive here would disable your RTX 3070.", "approved wording");
            using (var source = new HwndSource(new HwndSourceParameters("keys") { WindowStyle = 0 }))
                page.Root.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.Escape) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
            Check(tip.Visibility == Visibility.Collapsed, "Escape closes the pop-up");
            page.PointAt("M.2_2");
            page.Root.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = Mouse.PreviewMouseDownEvent });
            Check(tip.Visibility == Visibility.Collapsed, "a press outside closes the pop-up");

            // Hover comes and goes.
            var free = board.Slots["M.2_4"];
            free.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, 0) { RoutedEvent = Mouse.MouseEnterEvent });
            Check(tip.Visibility == Visibility.Visible && Words(tip).Contains("Both GPUs would stay at 8 lanes each."), "hover shows the pop-up");
            Check(Find<Button>(tries).Count() == 0, "hover selects nothing");
            free.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, 0) { RoutedEvent = Mouse.MouseLeaveEvent });
            Check(tip.Visibility == Visibility.Collapsed, "leaving hides it");

            // Selecting (a click, a tap, Enter and a screen reader all invoke the button).
            Click(board.Slots["M.2_3"]);
            Layout(1280, 1010);
            Check(tip.Visibility == Visibility.Visible, "selecting keeps the pop-up open for touch");
            string text = Words(tries);
            Check(text.Contains("Now") && text.Contains("With drive") && text.Contains("\u00d78") && text.Contains("\u00d74"), "current and proposed side by side");
            Check(AutomationProperties.GetItemStatus(board.Slots["M.2_3"]).Length > 0, "the selection is spoken");
            Click(board.Slots["M.2_1"]);
            Check(Words(tries) == text, "an installed drive cannot be replaced");
            Click(board.Slots["M.2_2"]);
            Check(Words(tries).Contains("Disabled") && AutomationProperties.GetItemStatus(board.Slots["M.2_3"]) == "", "another socket replaces the selection");
            Check(BoardMap.Report(view, "x") == readings && Field<BoardView>(page, "view") == view, "the readings are unchanged");
            Click(Find<Button>(tries).Single());
            Check(Find<Button>(tries).Count() == 0 && board.Slots.Values.All(b => AutomationProperties.GetItemStatus(b) == ""), "Clear preview");

            if (!string.IsNullOrEmpty(images))
            {
                Directory.CreateDirectory(images);
                // The board alone at the approved picture's own size, and the page at 200% scaling.
                var alone = new BoardDrawing(view) { Width = 1500, Height = 1880 };
                alone.Measure(new Size(1500, 1880)); alone.Arrange(new Rect(0, 0, 1500, 1880)); alone.UpdateLayout();
                Save(alone, 1500, 1880, 96, Path.Combine(images, "board-1500.png"));
                Layout(1280, 1010);
                Save(shell, 1280, 1010, 192, Path.Combine(images, "page-200.png"));
                foreach (var fold in Find<Expander>(page.Root)) fold.IsExpanded = true;
                Layout(1280, 1500);
                Save(shell, 1280, 1500, 96, Path.Combine(images, "page-open.png"));
            }

            // Long names, unknown states and a board without a drawing.
            var odd = BoardSamples.Hero();
            odd.Graphics.First().Name = "NVIDIA RTX PRO 6000 Blackwell Max-Q Workstation Edition With A Very Long Name";
            odd.Drives.First().Name = "Samsung SSD 990 EVO Plus Heatsink Special Edition Long Model Name 4TB";
            odd.Graphics.Last().DriverWidth = null; odd.Graphics.Last().Path[0].Width = null;
            odd.Slots.RemoveAll(x => x.Name.StartsWith("M.2_4"));
            page.Show(BoardMap.Resolve(odd));
            Layout(1280, 1010);
            board = Field<BoardDrawing>(page, "drawing");
            foreach (var id in new[] { "PCIEX16_1", "M.2_1" })
                foreach (var t in Find<TextBlock>(board.Slots[id]))
                {
                    var r = t.TransformToAncestor(board.Slots[id]).TransformBounds(new Rect(0, 0, t.ActualWidth, t.ActualHeight));
                    Check(r.Left >= 0 && r.Right <= board.Slots[id].ActualWidth, "a long name stays inside " + id);
                }
            Check(Words(board.Slots["PCIEX16_2"]).Contains("\u00d7?"), "an unknown width shows as unknown");
            Check(Words(board.Slots["M.2_4"]).Contains("Unknown"), "a missing row shows as unknown");
            if (!string.IsNullOrEmpty(images)) Save(shell, 1280, 1010, 96, Path.Combine(images, "page-long-names.png"));
            var other = BoardSamples.Hero(); other.Product = "Another board";
            page.Show(BoardMap.Resolve(other));
            Layout(1280, 1010);
            Check(Field<BoardDrawing>(page, "drawing") == null && Words(page.Root).Contains("no drawing for this exact board"), "another board gets the list, not this drawing");
            Console.WriteLine("Motherboard UI: " + passed + " checks passed");
        }
        finally { host.ForceClose(); }
    }
}
