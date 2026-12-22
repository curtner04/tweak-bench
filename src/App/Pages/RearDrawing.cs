using System;
using System.Collections.Generic;
using System.Linq;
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
    /// <summary>The ports on the back of the PC, seen from behind, in the same look as <see cref="BoardDrawing"/>. Every USB port is a real button.</summary>
    public sealed class RearDrawing : Viewbox
    {
        const double NameSize = 22, SmallSize = 20;
        public readonly Dictionary<string, Button> Ports = new Dictionary<string, Button>();
        readonly Dictionary<string, Rectangle> outlines = new Dictionary<string, Rectangle>();

        public RearDrawing(BoardView v)
        {
            BoardProfile p = v.Profile;
            Stretch = Stretch.Uniform;
            HorizontalAlignment = HorizontalAlignment.Left;
            VerticalAlignment = VerticalAlignment.Top;
            var canvas = new Canvas { Width = p.RearWidth, Height = p.RearHeight };
            Child = canvas;
            BoardDrawing.Put(canvas, new Rectangle { RadiusX = 28, RadiusY = 28, Fill = BoardDrawing.Paint("#111b24"), Stroke = BoardDrawing.Paint("#35495a"), StrokeThickness = 2.4 }, new BoardRect(0.5, 0.5, p.RearWidth - 1, p.RearHeight - 1));
            foreach (BoardShape s in p.RearShapes)
            {
                BoardDrawing.Put(canvas, new Rectangle { RadiusX = s.Radius, RadiusY = s.Radius, Fill = BoardDrawing.Paint("#1b2936") }, s.Rect);
                BoardDrawing.Center(canvas, BoardDrawing.Words(s.Label, NameSize, "#a2b1c1", s.Rect.Width - 12), s.Rect.X + s.Rect.Width / 2, s.Rect.Y + s.Rect.Height / 2);
            }
            int tab = 0;
            foreach (RearPortView x in v.Rear.OrderBy(x => x.Port.Rect.Y).ThenBy(x => x.Port.Rect.X))
            {
                Button b = Port(x);
                b.TabIndex = tab++;
                Ports[x.Id] = b;
                BoardDrawing.Put(canvas, b, x.Port.Rect);
            }
            KeyboardNavigation.SetTabNavigation(canvas, KeyboardNavigationMode.Local);
        }

        Button Port(RearPortView x)
        {
            string line = "#a2b1c1", text = "#a2b1c1", fill = null;
            switch (x.State)
            {
                case RearPortState.InUse: line = text = "#96ceff"; fill = "#182f46"; break;
                case RearPortState.Free: line = text = "#65ebc5"; fill = "#123732"; break;
                case RearPortState.Slower: case RearPortState.Fault: line = text = "#ffcb7b"; fill = "#352d21"; break;
            }
            var outline = new Rectangle { RadiusX = 12, RadiusY = 12, Fill = fill == null ? Brushes.Transparent : BoardDrawing.Paint(fill), Stroke = BoardDrawing.Paint(line), StrokeThickness = 2.4 };
            if (x.State == RearPortState.Unknown) outline.StrokeDashArray = new DoubleCollection { 5, 3 };
            outlines[x.Id] = outline;
            var ring = new Rectangle { RadiusX = 16, RadiusY = 16, Stroke = Brushes.White, StrokeThickness = 4, Margin = new Thickness(-5), Visibility = Visibility.Collapsed, IsHitTestVisible = false };

            double room = x.Port.Rect.Width - 14;
            var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
            words.Children.Add(Title(x.Label, text, room));
            TextBlock speed = BoardDrawing.Words(x.Port.SpeedText, SmallSize, text, room);
            speed.Margin = new Thickness(0, 7, 0, 0);
            words.Children.Add(speed);
            if (x.State == RearPortState.Slower || x.State == RearPortState.Fault)
            {
                TextBlock word = BoardDrawing.Words(x.StateWord, SmallSize, text, room);
                word.Margin = new Thickness(0, 5, 0, 0);
                words.Children.Add(word);
            }
            var face = new Grid();
            face.Children.Add(outline);
            face.Children.Add(ring);
            face.Children.Add(words);
            var b = new Button
            {
                Content = face, Template = (ControlTemplate)XamlReader.Parse(BoardDrawing.SlotTemplate), Cursor = Cursors.Hand, FocusVisualStyle = null, Tag = x,
                Padding = new Thickness(0), Margin = new Thickness(0), MinHeight = 0, MinWidth = 0, HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch
            };
            b.GotKeyboardFocus += (s, e) => ring.Visibility = Visibility.Visible;
            b.LostKeyboardFocus += (s, e) => ring.Visibility = Visibility.Collapsed;
            AutomationProperties.SetName(b, x.Port.Kind + " " + x.Id + ", " + (x.Device == null ? "" : UsbNames.Full(x.Device) + ", ") + x.StateWord + ", up to " + UsbNames.Speed(x.Port.MaxMbps));
            AutomationProperties.SetHelpText(b, x.Detail);
            AutomationProperties.SetAutomationId(b, "Rear_" + x.Id);
            return b;
        }

        /// <summary>Up to three lines, in smaller letters when one word is too wide. The pop-up has the full name.</summary>
        static TextBlock Title(string text, string colour, double room)
        {
            var t = new TextBlock { Text = text, FontFamily = new FontFamily("Segoe UI"), FontWeight = FontWeights.Bold, FontSize = NameSize, Foreground = BoardDrawing.Paint(colour), TextAlignment = TextAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
            double widest = text.Split(' ').Max(w => { t.Text = w; t.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity)); return t.DesiredSize.Width; });
            t.Text = text;
            if (widest > room) t.FontSize = NameSize * Math.Max(0.65, room / widest * 0.99);
            t.LineHeight = t.FontSize * 1.25;
            t.LineStackingStrategy = LineStackingStrategy.BlockLineHeight;
            t.MaxWidth = room;
            t.MaxHeight = t.LineHeight * 3 + 1;
            t.TextWrapping = TextWrapping.Wrap;
            t.TextTrimming = TextTrimming.CharacterEllipsis;
            return t;
        }

        /// <summary>While a person places a device: the ports it can be in stay bright, and the likely one gets a heavy outline. Null = back to normal.</summary>
        public void Offer(ICollection<string> possible, string likely)
        {
            foreach (var x in Ports)
            {
                bool can = possible == null || possible.Contains(x.Key);
                x.Value.Opacity = can ? 1 : 0.35;
                outlines[x.Key].StrokeThickness = possible != null && x.Key == likely ? 8 : 2.4;
                AutomationProperties.SetItemStatus(x.Value, possible == null || !can ? "" : x.Key == likely ? "Likely port" : "Possible port");
            }
        }
    }
}
