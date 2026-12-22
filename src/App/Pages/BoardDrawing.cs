using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Shapes;
using TweakBench.Tools;

namespace TweakBench.App
{
    /// <summary>
    /// The board as a scalable picture, in the approved look: dark in both themes, outlines and a few words. Every slot is a real button, so the
    /// mouse, a finger, the keyboard and a screen reader all reach the same thing. All sizes are in the profile's own units.
    /// </summary>
    public sealed class BoardDrawing : Viewbox
    {
        const string BoardFill = "#111b24", BoardLine = "#35495a", Part = "#1b2936", Grey = "#a2b1c1", White = "#e2e9f1", Blue = "#96ceff";
        internal const string SlotTemplate = "<ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' TargetType='Button'><Grid Background='Transparent'><ContentPresenter/></Grid></ControlTemplate>";

        public readonly Dictionary<string, Button> Slots = new Dictionary<string, Button>();
        readonly Dictionary<string, Rectangle> outlines = new Dictionary<string, Rectangle>();
        readonly BoardView view;

        public BoardDrawing(BoardView v)
        {
            view = v;
            BoardProfile p = v.Profile;
            Stretch = Stretch.Uniform;
            HorizontalAlignment = HorizontalAlignment.Left;
            VerticalAlignment = VerticalAlignment.Top;
            var canvas = new Canvas { Width = p.Width, Height = p.Height, SnapsToDevicePixels = false };
            Child = canvas;
            Put(canvas, new Rectangle { RadiusX = 36, RadiusY = 36, Fill = Paint(BoardFill), Stroke = Paint(BoardLine), StrokeThickness = 3 }, new BoardRect(0.5, 0.5, p.Width - 1, p.Height - 1));

            foreach (BoardShape s in p.Shapes)
            {
                Put(canvas, new Rectangle { RadiusX = s.Radius, RadiusY = s.Radius, Fill = Paint(Part) }, s.Rect);
                if (!string.IsNullOrEmpty(s.Label)) Center(canvas, Words(s.Label, 43.5, Grey, s.Rect.Width - 20), s.Rect.X + s.Rect.Width / 2, s.Rect.Y + s.Rect.Height / 2);
            }
            string total = BoardMap.MemoryTotal(v);
            if (total.Length > 0) Center(canvas, Words(total, 46.5, White, 460), p.MemoryTitleX, p.MemoryTitleY);
            Center(canvas, Words(p.Title.Replace(" ", "  "), 43.5, Grey, p.Width - 200), p.TitleX, p.TitleY);

            foreach (BoardSlotView x in v.Slots)
            {
                Button b = Slot(x);
                Slots[x.Id] = b;
                Put(canvas, b, x.Slot.Rect);
                if (x.Slot.Kind == BoardSlotKind.Memory) Center(canvas, Words(x.Id, 42, x.State == BoardSlotState.Installed ? Blue : Grey, 110), x.Slot.Rect.X + x.Slot.Rect.Width / 2, x.Slot.Rect.Y - 58);
            }
            int tab = 0;
            foreach (BoardSlotView x in v.Slots.OrderBy(x => x.Slot.Rect.Y).ThenBy(x => x.Slot.Rect.X)) Slots[x.Id].TabIndex = tab++;
            KeyboardNavigation.SetTabNavigation(canvas, KeyboardNavigationMode.Local);
        }

        /// <summary>Marks the socket being tried with a heavier outline (and in words for a screen reader), or none.</summary>
        public void Select(string id)
        {
            foreach (var o in outlines)
            {
                bool on = o.Key == id;
                o.Value.StrokeThickness = on ? 8 : 3;
                AutomationProperties.SetItemStatus(Slots[o.Key], on ? "Selected for a new drive" : "");
            }
        }

        // ------------------------------------------------------------------ one slot

        static void Colours(BoardSlotView x, out string line, out string text, out string fill)
        {
            line = text = Grey;
            fill = null;
            switch (x.State)
            {
                case BoardSlotState.Installed: line = text = Blue; fill = x.Slot.Kind == BoardSlotKind.Memory ? "#1b4161" : "#182f46"; break;
                case BoardSlotState.Free: line = text = "#65ebc5"; fill = "#123732"; break;
                case BoardSlotState.Shared: line = text = "#ffcb7b"; fill = "#352d21"; break;
                case BoardSlotState.Empty: line = "#506475"; break;
                case BoardSlotState.Disabled: fill = Part; break;
            }
        }

        Button Slot(BoardSlotView x)
        {
            string line, text, fill;
            Colours(x, out line, out text, out fill);
            BoardRect r = x.Slot.Rect;
            double radius = x.Slot.Kind == BoardSlotKind.Cpu ? 32 : x.Slot.Kind == BoardSlotKind.Memory ? 14 : 16;
            var face = new Grid();
            var outline = new Rectangle { RadiusX = radius, RadiusY = radius, Fill = fill == null ? Brushes.Transparent : Paint(fill), Stroke = Paint(line), StrokeThickness = 3 };
            // Dashes set the two uncertain states apart from Empty without relying on colour.
            if (x.State == BoardSlotState.Unknown || x.State == BoardSlotState.Disabled) outline.StrokeDashArray = new DoubleCollection { 5, 3 };
            outlines[x.Id] = outline;
            face.Children.Add(outline);
            var ring = new Rectangle { RadiusX = radius + 8, RadiusY = radius + 8, Stroke = Brushes.White, StrokeThickness = 5, Margin = new Thickness(-11), Visibility = Visibility.Collapsed, IsHitTestVisible = false };
            face.Children.Add(ring);
            face.Children.Add(Label(x, text));

            var b = new Button
            {
                Content = face, Template = (ControlTemplate)XamlReader.Parse(SlotTemplate), Cursor = Cursors.Hand, FocusVisualStyle = null, Tag = x,
                Padding = new Thickness(0), Margin = new Thickness(0), MinHeight = 0, MinWidth = 0, HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch
            };
            b.GotKeyboardFocus += (s, e) => ring.Visibility = Visibility.Visible;
            b.LostKeyboardFocus += (s, e) => ring.Visibility = Visibility.Collapsed;
            AutomationProperties.SetName(b, SpokenName(x));
            AutomationProperties.SetHelpText(b, x.Detail);
            AutomationProperties.SetAutomationId(b, "Slot_" + Regex.Replace(x.Id, @"\W", "_"));
            return b;
        }

        /// <summary>"PCIEX16_2, RTX 3070, Installed, 8 lanes": the slot, what is in it and its state, whatever the picture has room for.</summary>
        static string SpokenName(BoardSlotView x)
        {
            string s = x.Id + ", ";
            if (x.Label != x.StateWord && x.Label != "In use") s += x.Label.Replace("  ", " ") + ", ";
            s += x.StateWord + (x.State == BoardSlotState.Shared ? " lanes" : "");
            if (x.HasGraphics) s += x.Width.HasValue ? ", " + x.Width + " lanes" : ", lane width unknown";
            return s;
        }

        static FrameworkElement Label(BoardSlotView x, string colour)
        {
            BoardRect r = x.Slot.Rect;
            if (x.Slot.Kind == BoardSlotKind.Memory)
            {
                TextBlock t = Words(x.Label, 46.5, colour, r.Height - 30);
                t.LayoutTransform = new RotateTransform(-90);
                return t;
            }
            if (x.Slot.Kind == BoardSlotKind.Cpu)
            {
                var g = new Grid();
                g.Children.Add(new Rectangle { RadiusX = 24, RadiusY = 24, Stroke = Paint("#375976"), StrokeThickness = 2, Margin = new Thickness(29) });
                string family, model;
                if (x.State == BoardSlotState.Installed) BoardNames.SplitCpu(x.Label, out family, out model);
                else { family = "CPU"; model = x.StateWord; }
                var c = new Canvas();
                Center(c, Words(family, 51.5, colour, r.Width - 80), r.Width / 2, 166);
                Center(c, Words(model, 72, White, r.Width - 80), r.Width / 2, 267);
                g.Children.Add(c);
                return g;
            }
            if (x.HasGraphics)
            {
                var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
                TextBlock name = Words(x.Label, 46.5, colour, r.Width - 220);
                TextBlock width = Words(x.WidthText, 46.5, colour, 120);
                width.Margin = new Thickness(68, 0, 0, 0);
                row.Children.Add(name);
                row.Children.Add(width);
                return row;
            }
            return Words(x.Id + "   " + x.Label, x.State == BoardSlotState.Installed && x.Slot.Kind == BoardSlotKind.Drive ? 39.5 : 45, colour, r.Width - 40);
        }

        // ------------------------------------------------------------------ helpers

        internal static Brush Paint(string colour) { var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(colour)); b.Freeze(); return b; }

        /// <summary>One bold line that shrinks to fit (to 65%), then ends in "...". The full text is in the pop-up and the list.</summary>
        internal static TextBlock Words(string text, double size, string colour, double room)
        {
            var t = new TextBlock { Text = text, FontFamily = new FontFamily("Segoe UI"), FontWeight = FontWeights.Bold, FontSize = size, Foreground = Paint(colour), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
            t.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            if (t.DesiredSize.Width > room) t.FontSize = size * Math.Max(0.65, room / t.DesiredSize.Width * 0.995);
            t.MaxWidth = room;
            t.TextTrimming = TextTrimming.CharacterEllipsis;
            return t;
        }

        internal static void Put(Canvas canvas, FrameworkElement e, BoardRect r)
        {
            e.Width = r.Width;
            e.Height = r.Height;
            Canvas.SetLeft(e, r.X);
            Canvas.SetTop(e, r.Y);
            canvas.Children.Add(e);
        }

        /// <summary>Puts the middle of the capital letters at (x, y).</summary>
        internal static void Center(Canvas canvas, TextBlock t, double x, double y)
        {
            t.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            Canvas.SetLeft(t, x - t.DesiredSize.Width / 2);
            Canvas.SetTop(t, y - 0.729 * t.FontSize);
            canvas.Children.Add(t);
        }
    }
}
