using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using TweakBench.Tools;

namespace TweakBench.App
{
    /// <summary>
    /// Motherboard: the PC's own board with what is in each slot, and what a new drive in an empty socket would do to the graphics cards.
    /// Read-only: trying a drive is worked out on a copy, and nothing on the PC changes.
    /// </summary>
    public sealed class MotherboardPage : PageBase
    {
        const double BoardWidth = 640, SideWidth = 330, Gap = 18, StackBelow = 800;

        BoardView view;
        BoardDrawing drawing;
        bool reading;
        string trying;

        readonly Grid layout = new Grid();
        readonly StackPanel boardPanel = new StackPanel(), side = new StackPanel();
        readonly StackPanel tryBody = new StackPanel();
        readonly Canvas overlay = new Canvas { IsHitTestVisible = false };
        Border tip;
        TextBlock tipHeading, tipText;
        // The slot under the mouse, and the one kept open by a click, a tap or the keyboard.
        Button hovered, pinned;
        ScrollViewer scroller;
        bool stacked;

        public MotherboardPage(UiContext ctx) : base(ctx) { }

        public override string Id { get { return "motherboard"; } }
        public override string Title { get { return "Motherboard"; } }
        public override string Subtitle { get { return "See what is in each slot, and what a new drive would do before you buy it."; } }
        public override string Glyph { get { return "\uE950"; } }

        protected override FrameworkElement Build()
        {
            tipHeading = new TextBlock { FontWeight = FontWeights.SemiBold, FontSize = 14, TextWrapping = TextWrapping.Wrap, Foreground = Brushes.White };
            tipText = new TextBlock { FontSize = 14, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 0), Foreground = new SolidColorBrush(Color.FromRgb(0xF1, 0xF6, 0xFC)) };
            tip = new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(0x11, 0x1b, 0x24)), BorderBrush = new SolidColorBrush(Color.FromRgb(0x46, 0x56, 0x64)), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(11),
                Padding = new Thickness(15, 10, 15, 11), MaxWidth = 310, Visibility = Visibility.Collapsed, Child = Ui.Stack(0, tipHeading, tipText),
                Effect = new DropShadowEffect { BlurRadius = 20, ShadowDepth = 5, Opacity = 0.4 }
            };
            overlay.Children.Add(tip);

            layout.Children.Add(boardPanel);
            layout.Children.Add(side);
            Arrange(false);
            var root = new Grid { Background = Brushes.Transparent };
            root.Children.Add(layout);
            root.Children.Add(overlay);
            root.SizeChanged += (s, e) => { if (e.WidthChanged) Arrange(root.ActualWidth < StackBelow); PlaceTip(); };
            root.PreviewMouseDown += (s, e) => { if (SlotOf(e.OriginalSource) == null) HideTip(); };
            root.PreviewKeyDown += (s, e) => { if (e.Key == Key.Escape && tip.Visibility == Visibility.Visible) { HideTip(); e.Handled = true; } };
            root.Loaded += (s, e) => WatchScrolling(root);
            root.IsVisibleChanged += (s, e) => { if (!root.IsVisible) HideTip(); };

            if (Ctx.IsDemo) Show(BoardMap.Resolve(BoardSamples.Hero()));
            else
            {
                boardPanel.Children.Add(Ui.Para("Reading your motherboard..."));
                Refresh();
            }
            return root;
        }

        void Refresh()
        {
            if (Ctx.IsDemo || reading) return;
            reading = true;
            BoardView result = null;
            Ctx.RunInBackground("Reading the motherboard", () => result = BoardMap.Resolve(BoardReader.Read(Ctx.System)),
                () => { reading = false; Show(result); Ctx.SetStatus("Motherboard read at " + result.Snapshot.Read.ToShortTimeString() + "."); },
                ex =>
                {
                    reading = false;
                    Ctx.SetStatus("Reading the motherboard failed: " + ex.Message, true);
                    if (view != null) return; // the last reading stays
                    boardPanel.Children.Clear();
                    boardPanel.Children.Add(Ui.Note("The motherboard could not be read: " + ex.Message, "Bad"));
                    boardPanel.Children.Add(RefreshButton());
                });
        }

        Button RefreshButton() { return Ui.IconButton("\uE72C", "Refresh", Refresh, "Ghost", "Read the motherboard again"); }

        void Copy()
        {
            Ui.CopyText(BoardMap.Report(view, "Tweak Bench " + Release.Version + " motherboard map"));
            Ctx.SetStatus("Copied. It has no serial numbers.");
        }

        // ------------------------------------------------------------------ layout

        void Arrange(bool narrow)
        {
            if (layout.ColumnDefinitions.Count > 0 && narrow == stacked) return;
            stacked = narrow;
            layout.ColumnDefinitions.Clear();
            layout.RowDefinitions.Clear();
            layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MaxWidth = narrow ? double.PositiveInfinity : BoardWidth });
            layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            if (narrow) layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            else layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(SideWidth + Gap) });
            Grid.SetColumn(side, narrow ? 0 : 1);
            Grid.SetRow(side, narrow ? 1 : 0);
            side.Margin = narrow ? new Thickness(0, Gap, 0, 0) : new Thickness(Gap, 0, 0, 0);
        }

        /// <summary>Shows a reading. The tests call it with made-up ones.</summary>
        public void Show(BoardView v)
        {
            HideTip();
            string keep = trying;
            view = v;
            trying = null;
            drawing = null;
            boardPanel.Children.Clear();
            side.Children.Clear();
            var buttons = Ui.Row(8, RefreshButton(), Ui.IconButton("\uE8C8", "Copy", Copy, "Ghost", "Copy the map as text, without serial numbers"));
            buttons.Margin = new Thickness(0, 0, 0, 10);
            side.Children.Add(buttons);

            if (v.Profile == null)
            {
                boardPanel.Children.Add(Ui.Note("Tweak Bench has no drawing for this exact board (" + BoardNames.Board(v.Snapshot) + "), so here is what its firmware reports. Check the board's manual before you add a drive: a socket can share lanes with a graphics card.", "Info"));
                boardPanel.Children.Add(ToolsUi.GroupCard("Slots", null, BoardMap.Unmatched(v.Snapshot).Select(r => Line(r.Key, r.Value)).DefaultIfEmpty(Ui.Para("The firmware lists no slots."))));
            }
            else
            {
                drawing = new BoardDrawing(v) { MaxWidth = BoardWidth };
                AutomationProperties.SetName(drawing, "Motherboard map");
                foreach (Button b in drawing.Slots.Values) Wire(b);
                boardPanel.Children.Add(drawing);
                var card = ToolsUi.GroupCard("Try a new drive", null, new UIElement[] { tryBody.Parent == null ? tryBody : Detach(tryBody) });
                AutomationProperties.SetLiveSetting(tryBody, AutomationLiveSetting.Polite);
                side.Children.Add(card);
                side.Children.Add(Fold("All slots as a list", v.Slots.Select(x => Line(x.Heading, x.Detail == x.StateWord ? "" : x.Detail))));
            }
            side.Children.Add(Fold("About this map", About(v)));
            if (drawing != null) Try(keep != null && BoardMap.Preview(v, keep).Allowed ? keep : null);
        }

        static UIElement Detach(FrameworkElement e) { ((Panel)e.Parent).Children.Remove(e); return e; }

        static FrameworkElement Line(string head, string text)
        {
            var s = Ui.Stack(0, Ui.Text(head, "Text", true, 13, true));
            if (!string.IsNullOrEmpty(text)) s.Children.Add(Ui.Para(text));
            s.Margin = new Thickness(0, 0, 0, 9);
            return s;
        }

        static Border Fold(string title, IEnumerable<UIElement> rows)
        {
            var body = new StackPanel { Margin = new Thickness(0, 10, 0, 0) };
            foreach (UIElement r in rows) body.Children.Add(r);
            var fold = new Expander { Header = Ui.Text(title, "Text", true, 14), Content = body };
            AutomationProperties.SetName(fold, title);
            var card = Ui.Card(fold);
            card.Margin = new Thickness(0, 0, 0, 14);
            return card;
        }

        IEnumerable<UIElement> About(BoardView v)
        {
            BoardSnapshot s = v.Snapshot;
            yield return Line(BoardNames.Board(s) + (s.Revision.Length > 0 ? ", " + s.Revision : ""), s.Cpu.Length > 0 ? BoardNames.CleanCpu(s.Cpu) : "Processor unknown");
            if (v.RulesProblem != null) yield return Line("Effects on lanes are not shown", v.RulesProblem);
            foreach (string p in s.Problems) yield return Line("Could not be read", p);
            if (v.Elsewhere.Count > 0) yield return Line(v.Profile == null ? "Detected devices" : "Not on the map", string.Join(Environment.NewLine, v.Elsewhere.Select(d => BoardNames.Full(d) + ": " + BoardMap.ElsewhereText(v, d))));
            if (v.Profile != null)
            {
                yield return Line("What it cannot tell", "Fewer lanes does not say how much slower a card gets. Whether a drive fits under a cooler or a large graphics card is not known either.");
                foreach (string n in v.Profile.Notes) yield return Line("Slot names", n);
            }
            yield return Line("Where it comes from", string.Join(Environment.NewLine, s.Sources.Select(x => x.Key + ": " + x.Value)));
            if (v.Profile != null)
                foreach (var r in v.Profile.References)
                {
                    string address = r.Value;
                    Button b = Ui.Button(new TextBlock { Text = r.Key, TextWrapping = TextWrapping.Wrap }, () => Open(address), "Small", address);
                    b.HorizontalAlignment = HorizontalAlignment.Left;
                    b.Margin = new Thickness(0, 0, 0, 8);
                    AutomationProperties.SetName(b, r.Key);
                    yield return b;
                }
            yield return Ui.Para("Read at " + s.Read.ToShortTimeString() + ". Tweak Bench only reads. It keeps no serial numbers and sends nothing.", "Muted", 12);
        }

        void Open(string address)
        {
            try { Process.Start(new ProcessStartInfo(address) { UseShellExecute = true })?.Dispose(); }
            catch (Exception ex) { Ctx.SetStatus("Could not open it: " + ex.Message, true); }
        }

        // ------------------------------------------------------------------ trying a drive

        /// <summary>Shows what a drive in this socket would do next to the current readings, or clears it (null).</summary>
        void Try(string id)
        {
            trying = id;
            drawing.Select(id);
            tryBody.Children.Clear();
            if (id == null)
            {
                bool any = view.Slots.Any(x => BoardMap.Preview(view, x.Id).Allowed);
                tryBody.Children.Add(Ui.Para(any ? "Select a Free or Shared socket on the board." : view.Slots.Any(x => x.Slot.Kind == BoardSlotKind.Drive && x.State == BoardSlotState.Unknown) ? "The effect of a new drive is not known for this setup. \"About this map\" says why." : "No empty drive socket was found."));
                return;
            }
            BoardPreview p = BoardMap.Preview(view, id);
            tryBody.Children.Add(Ui.Text(p.Title, "Text", true, 14, true));
            var what = Ui.Para(p.Text, "Text");
            what.Margin = new Thickness(0, 3, 0, 10);
            tryBody.Children.Add(what);

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(64) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(92) });
            Row(grid, "", "Now", "With drive", null, true);
            foreach (LaneChange c in p.Cards) Row(grid, c.Name, c.Now.HasValue ? BoardMap.Lanes(c.Now) : "Unknown", c.After == 0 ? "Disabled" : BoardMap.Lanes(c.After), c.Changes ? "Warn" : null, false);
            tryBody.Children.Add(grid);
            var socket = Ui.Para(BoardMap.SocketText(view.Find(id).Slot));
            socket.Margin = new Thickness(0, 10, 0, 10);
            tryBody.Children.Add(socket);
            Button clear = Ui.Button("Clear preview", () => { Button b = drawing.Slots[trying]; Try(null); HideTip(); b.Focus(); HideTip(); }, "Small", "Go back to the current state");
            clear.HorizontalAlignment = HorizontalAlignment.Left;
            tryBody.Children.Add(clear);
        }

        static void Row(Grid grid, string a, string b, string c, string colour, bool head)
        {
            int row = grid.RowDefinitions.Count;
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            string[] cells = { a, b, c };
            for (int i = 0; i < 3; i++)
            {
                TextBlock t = Ui.Text(cells[i], head ? "Muted" : i == 2 && colour != null ? colour : "Text", !head && i == 2, head ? 12 : 14, true);
                t.Margin = new Thickness(0, 3, 8, 3);
                Grid.SetRow(t, row);
                Grid.SetColumn(t, i);
                grid.Children.Add(t);
            }
        }

        // ------------------------------------------------------------------ the pop-up

        void Wire(Button b)
        {
            b.MouseEnter += (s, e) => { hovered = b; UpdateTip(); };
            b.MouseLeave += (s, e) => { if (hovered == b) hovered = null; UpdateTip(); };
            b.GotKeyboardFocus += (s, e) => { if (InputManager.Current.MostRecentInputDevice is KeyboardDevice) { pinned = b; UpdateTip(); } };
            b.LostKeyboardFocus += (s, e) => { if (pinned == b) { pinned = null; UpdateTip(); } };
            b.Click += (s, e) => Choose(b);
        }

        /// <summary>A click, a tap, Enter or Space: keeps the pop-up open, and tries a drive when the socket allows it.</summary>
        void Choose(Button b)
        {
            pinned = b;
            string id = ((BoardSlotView)b.Tag).Id;
            if (BoardMap.Preview(view, id).Allowed) Try(id);
            UpdateTip();
        }

        /// <summary>For the screenshots: the same as pointing at the slot, or (<paramref name="select"/>) selecting it.</summary>
        public void PointAt(string id, bool select = false)
        {
            HideTip();
            Button b = drawing.Slots[id];
            if (select) { Choose(b); return; }
            pinned = b;
            UpdateTip();
        }

        static Button SlotOf(object source)
        {
            for (var d = source as DependencyObject; d != null; d = d is Visual ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
                if (d is Button && ((Button)d).Tag is BoardSlotView) return (Button)d;
            return null;
        }

        void HideTip() { hovered = pinned = null; UpdateTip(); }

        void UpdateTip()
        {
            Button b = hovered ?? pinned;
            if (b == null) { tip.Visibility = Visibility.Collapsed; return; }
            var x = (BoardSlotView)b.Tag;
            tipHeading.Text = x.Heading;
            tipText.Text = x.Detail;
            tip.Visibility = Visibility.Visible;
            PlaceTip();
        }

        void WatchScrolling(DependencyObject from)
        {
            if (scroller != null) return;
            for (DependencyObject d = from; d != null && scroller == null; d = VisualTreeHelper.GetParent(d)) scroller = d as ScrollViewer;
            if (scroller != null) scroller.ScrollChanged += (s, e) => PlaceTip();
        }

        /// <summary>Beside the slot, never on it, and inside the visible part of the page. Hidden while its slot is scrolled out of view.</summary>
        void PlaceTip()
        {
            Button b = hovered ?? pinned;
            if (b == null || b.ActualWidth <= 0 || overlay.ActualWidth <= 0) return;
            Rect slot = b.TransformToVisual(overlay).TransformBounds(new Rect(0, 0, b.ActualWidth, b.ActualHeight));
            Rect room = scroller == null ? new Rect(0, 0, overlay.ActualWidth, overlay.ActualHeight) : scroller.TransformToVisual(overlay).TransformBounds(new Rect(0, 0, scroller.ViewportWidth, scroller.ViewportHeight));
            tip.Visibility = slot.IntersectsWith(room) ? Visibility.Visible : Visibility.Collapsed;
            if (tip.Visibility != Visibility.Visible) return;
            // New text only marks the text block itself; its parents would hand back their old size.
            tip.Child.InvalidateMeasure();
            tip.InvalidateMeasure();
            tip.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            Point at = TipPosition(slot, tip.DesiredSize, room);
            Canvas.SetLeft(tip, at.X);
            Canvas.SetTop(tip, at.Y);
        }

        /// <summary>Above the slot, else below, else to a side; if nothing fits (a tiny window), the corner of the room that covers least of it.</summary>
        public static Point TipPosition(Rect slot, Size size, Rect room)
        {
            const double Space = 9, Edge = 6;
            Func<double, double> x = v => Math.Max(room.Left + Edge, Math.Min(v, room.Right - Edge - size.Width)), y = v => Math.Max(room.Top + Edge, Math.Min(v, room.Bottom - Edge - size.Height));
            double midX = x(slot.Left + (slot.Width - size.Width) / 2), midY = y(slot.Top + (slot.Height - size.Height) / 2);
            if (slot.Top - Space - size.Height >= room.Top + Edge) return new Point(midX, slot.Top - Space - size.Height);
            if (slot.Bottom + Space + size.Height <= room.Bottom - Edge) return new Point(midX, slot.Bottom + Space);
            if (slot.Right + Space + size.Width <= room.Right - Edge) return new Point(slot.Right + Space, midY);
            if (slot.Left - Space - size.Width >= room.Left + Edge) return new Point(slot.Left - Space - size.Width, midY);
            return new[] { new Point(midX, y(double.MinValue)), new Point(midX, y(double.MaxValue)), new Point(x(double.MinValue), midY), new Point(x(double.MaxValue), midY) }
                .OrderBy(p => { Rect r = Rect.Intersect(slot, new Rect(p, size)); return r.IsEmpty ? 0 : r.Width * r.Height; }).First();
        }
    }
}
