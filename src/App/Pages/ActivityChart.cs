using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using TweakBench.Tools;

namespace TweakBench.App
{
    /// <summary>
    /// Network activity over time, as two charts on one time axis (never one chart with two scales): download speed as a line, and new
    /// connections per bar stacked by app (the five busiest apps in their own colours, the rest as Other). Drops are red bands across both.
    /// Hovering shows the numbers for that moment. Code-built WPF; colours come from the theme (Series1-5, SeriesOther, Bad).
    /// </summary>
    public sealed class ActivityChart
    {
        const double LineHeight = 80, BarHeight = 110, BlipHeight = 34, Gap = 30, AxisHeight = 18, TitleHeight = 18;
        static readonly string[] SeriesKeys = { "Series1", "Series2", "Series3", "Series4", "Series5" };

        readonly List<ChartBucket> buckets;
        readonly List<NetDrop> drops;
        readonly List<string> apps;
        readonly List<NetMark> marks;
        readonly bool shortTimes, showBlips;
        readonly Canvas canvas = new Canvas { ClipToBounds = true, Background = Brushes.Transparent };
        readonly Line cursor = new Line { StrokeThickness = 1, IsHitTestVisible = false, Visibility = Visibility.Collapsed };
        readonly Border tip = new Border { Padding = new Thickness(10, 7, 10, 7), CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1), IsHitTestVisible = false, Visibility = Visibility.Collapsed, MaxWidth = 320 };
        readonly TextBlock tipText = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12 };
        double plotLeft = 44, plotWidth;
        public readonly FrameworkElement Root;

        /// <param name="palette">Apps in colour order, shared by every chart on a card so an app keeps its colour; null picks this chart's busiest.</param>
        /// <param name="marks">Changes the user marked, drawn as dashed lines.</param>
        /// <param name="showBlips">Adds a lane with the short blips per bar (the overview; blips are counted per minute).</param>
        public ActivityChart(List<ChartBucket> buckets, List<NetDrop> drops, bool shortTimes, List<string> palette = null, List<NetMark> marks = null, bool showBlips = false)
        {
            this.marks = marks ?? new List<NetMark>();
            this.showBlips = showBlips;
            this.buckets = buckets ?? new List<ChartBucket>();
            this.drops = (drops ?? new List<NetDrop>()).Where(d => d.Kind == NetDrop.KindDrop).ToList();
            this.shortTimes = shortTimes;
            apps = (palette ?? ChartData.TopApps(this.buckets, SeriesKeys.Length)).Take(SeriesKeys.Length).ToList();

            var stack = new StackPanel();
            stack.Children.Add(Legend());
            canvas.Height = TitleHeight + LineHeight + Gap + (showBlips ? TitleHeight + BlipHeight + Gap : 0) + TitleHeight + BarHeight + AxisHeight;
            canvas.SizeChanged += (s, e) => Draw();
            canvas.MouseMove += OnMove;
            canvas.MouseLeave += (s, e) => { cursor.Visibility = Visibility.Collapsed; tip.Visibility = Visibility.Collapsed; };
            Ui.Ref(cursor, Shape.StrokeProperty, "Muted");
            Ui.Ref(tip, Border.BackgroundProperty, "Card2");
            Ui.Ref(tip, Border.BorderBrushProperty, "Border");
            Ui.Ref(tipText, TextBlock.ForegroundProperty, "Text");
            tip.Child = tipText;
            stack.Children.Add(canvas);
            Root = stack;
        }

        FrameworkElement Legend()
        {
            var wrap = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
            // Slot i keeps its colour even when an earlier app has nothing in this chart.
            for (int i = 0; i < apps.Count; i++)
                if (buckets.Any(b => { int n; return b.NewByApp.TryGetValue(apps[i], out n) && n > 0; })) wrap.Children.Add(Key(SeriesKeys[i], apps[i], false));
            if (buckets.Any(b => b.NewByApp.Keys.Any(k => !apps.Contains(k, StringComparer.OrdinalIgnoreCase)))) wrap.Children.Add(Key("SeriesOther", "Other apps", false));
            if (drops.Count > 0) wrap.Children.Add(Key("Bad", "Connection drop", true));
            if (marks.Count > 0) wrap.Children.Add(Key("Muted", "Your change", true));
            return wrap;
        }

        static FrameworkElement Key(string brush, string label, bool band)
        {
            var swatch = new Border { Width = band ? 6 : 10, Height = band ? 14 : 10, CornerRadius = new CornerRadius(band ? 1 : 3), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) };
            Ui.Ref(swatch, Border.BackgroundProperty, brush);
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 16, 4) };
            row.Children.Add(swatch);
            row.Children.Add(Ui.Text(label, "Text", false, 12));
            return row;
        }

        static TextBlock Label(string text, double x, double y, bool right = false)
        {
            var t = Ui.Text(text, "Muted", false, 11);
            t.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            Canvas.SetLeft(t, right ? x - t.DesiredSize.Width : x);
            Canvas.SetTop(t, y);
            return t;
        }

        Line Rule(double x1, double y1, double x2, double y2, string brush, double thickness = 1)
        {
            var l = new Line { X1 = x1, Y1 = y1, X2 = x2, Y2 = y2, StrokeThickness = thickness, SnapsToDevicePixels = true, IsHitTestVisible = false };
            Ui.Ref(l, Shape.StrokeProperty, brush);
            return l;
        }

        static string Mbps(double bps) { return NetActivity.Rate(bps).Replace(" Mbps", ""); }

        void Draw()
        {
            canvas.Children.Clear();
            double width = canvas.ActualWidth;
            if (width < 120 || buckets.Count == 0) return;
            plotWidth = width - plotLeft - 4;
            DateTime from = buckets[0].Start, to = buckets[buckets.Count - 1].End;
            double span = Math.Max(1, (to - from).TotalSeconds);
            Func<DateTime, double> X = t => plotLeft + plotWidth * (t - from).TotalSeconds / span;

            double lineTop = TitleHeight, lineBottom = lineTop + LineHeight;
            double blipTop = lineBottom + Gap + TitleHeight, blipBottom = blipTop + BlipHeight;
            double barTop = (showBlips ? blipBottom : lineBottom) + Gap + TitleHeight, barBottom = barTop + BarHeight;
            var lanes = new List<Tuple<double, double>> { Tuple.Create(lineTop, lineBottom), Tuple.Create(barTop, barBottom) };
            if (showBlips) lanes.Insert(1, Tuple.Create(blipTop, blipBottom));

            // Drop bands first, under the data.
            foreach (var d in drops)
            {
                if (d.End < from || d.Start > to) continue;
                double x1 = Math.Max(plotLeft, X(d.Start)), x2 = Math.Min(plotLeft + plotWidth, Math.Max(X(d.End), x1 + 3));
                foreach (var lane in lanes)
                {
                    var band = new Rectangle { Width = x2 - x1, Height = lane.Item2 - lane.Item1, Opacity = 0.22, IsHitTestVisible = false };
                    Ui.Ref(band, Shape.FillProperty, "Bad");
                    Canvas.SetLeft(band, x1); Canvas.SetTop(band, lane.Item1);
                    canvas.Children.Add(band);
                    canvas.Children.Add(Rule(x1, lane.Item1, x1, lane.Item2, "Bad", 2));
                }
            }

            // Download speed (one series: the title names it, no legend entry).
            double maxRx = Math.Max(1e5, buckets.Max(b => b.RxBps));
            canvas.Children.Add(Label("Download speed (Mbps)", plotLeft, 0));
            canvas.Children.Add(Rule(plotLeft, lineBottom + 0.5, plotLeft + plotWidth, lineBottom + 0.5, "Border"));
            canvas.Children.Add(Rule(plotLeft, lineTop + 0.5, plotLeft + plotWidth, lineTop + 0.5, "Border"));
            canvas.Children.Add(Label(Mbps(maxRx), plotLeft - 6, lineTop - 7, true));
            canvas.Children.Add(Label("0", plotLeft - 6, lineBottom - 7, true));
            var segment = new PointCollection();
            Action flush = () =>
            {
                if (segment.Count == 0) return;
                var p = new Polyline { Points = segment, StrokeThickness = 2, StrokeLineJoin = PenLineJoin.Round, IsHitTestVisible = false };
                Ui.Ref(p, Shape.StrokeProperty, "Accent");
                canvas.Children.Add(p);
                segment = new PointCollection();
            };
            foreach (var b in buckets)
            {
                if (!b.HasData) { flush(); continue; }
                double x = X(b.Start.AddTicks((b.End - b.Start).Ticks / 2));
                segment.Add(new Point(x, lineBottom - LineHeight * Math.Min(1, b.RxBps / maxRx)));
            }
            flush();

            double slot = plotWidth / buckets.Count;
            double gap = slot >= 6 ? 2 : slot >= 3 ? 1 : 0;

            // Short blips per bar (one series: the title names it), in the drop colour: a blip is a drop too short to count.
            if (showBlips)
            {
                int maxBlips = Math.Max(3, buckets.Max(b => b.Blips));
                canvas.Children.Add(Label("Short blips (1 or 2 seconds without internet)", plotLeft, lineBottom + Gap));
                canvas.Children.Add(Rule(plotLeft, blipBottom + 0.5, plotLeft + plotWidth, blipBottom + 0.5, "Border"));
                canvas.Children.Add(Label(maxBlips.ToString("N0", CultureInfo.CurrentCulture), plotLeft - 6, blipTop - 7, true));
                canvas.Children.Add(Label("0", plotLeft - 6, blipBottom - 7, true));
                for (int i = 0; i < buckets.Count; i++)
                {
                    var b = buckets[i];
                    if (!b.HasData || b.Blips <= 0) continue;
                    double h = Math.Max(2, BlipHeight * b.Blips / maxBlips), w = Math.Max(1, slot - gap);
                    var r = new Rectangle { Width = w, Height = h, IsHitTestVisible = false, RadiusX = w >= 6 ? 2 : 0, RadiusY = w >= 6 ? 2 : 0 };
                    Ui.Ref(r, Shape.FillProperty, "Bad");
                    Canvas.SetLeft(r, X(b.Start) + gap / 2); Canvas.SetTop(r, blipBottom - h);
                    canvas.Children.Add(r);
                }
            }

            // New connections per bar, stacked by app.
            int maxNew = Math.Max(10, buckets.Max(b => b.New));
            canvas.Children.Add(Label("New connections, by app", plotLeft, barTop - TitleHeight));
            canvas.Children.Add(Rule(plotLeft, barBottom + 0.5, plotLeft + plotWidth, barBottom + 0.5, "Border"));
            canvas.Children.Add(Rule(plotLeft, barTop + 0.5, plotLeft + plotWidth, barTop + 0.5, "Border"));
            canvas.Children.Add(Label(maxNew.ToString("N0", CultureInfo.CurrentCulture), plotLeft - 6, barTop - 7, true));
            canvas.Children.Add(Label("0", plotLeft - 6, barBottom - 7, true));
            for (int i = 0; i < buckets.Count; i++)
            {
                var b = buckets[i];
                if (!b.HasData || b.New <= 0) continue;
                double x = X(b.Start) + gap / 2, w = Math.Max(1, slot - gap), y = barBottom;
                var parts = new List<Tuple<string, int>>();
                for (int k = 0; k < apps.Count; k++) { int n; if (b.NewByApp.TryGetValue(apps[k], out n) && n > 0) parts.Add(Tuple.Create(SeriesKeys[k], n)); }
                int other = Math.Max(0, b.New - parts.Sum(p => p.Item2));
                if (other > 0) parts.Add(Tuple.Create("SeriesOther", other));
                for (int k = 0; k < parts.Count; k++)
                {
                    double h = BarHeight * parts[k].Item2 / maxNew;
                    bool topSegment = k == parts.Count - 1;
                    double segGap = !topSegment && h > 3 && gap > 0 ? 1 : 0;   // a hairline of surface between stacked fills
                    var r = new Rectangle { Width = w, Height = Math.Max(0.5, h - segGap), IsHitTestVisible = false, RadiusX = topSegment && w >= 6 ? 2 : 0, RadiusY = topSegment && w >= 6 ? 2 : 0 };
                    Ui.Ref(r, Shape.FillProperty, parts[k].Item1);
                    Canvas.SetLeft(r, x); Canvas.SetTop(r, y - h);
                    canvas.Children.Add(r);
                    y -= h;
                }
            }

            // The user's changes: a dashed line through every lane, named at the top.
            foreach (var m in marks)
            {
                if (m.Time < from || m.Time > to) continue;
                double x = Math.Round(X(m.Time)) + 0.5;
                var l = Rule(x, lineTop, x, barBottom, "Text", 1.5);
                l.StrokeDashArray = new DoubleCollection { 4, 3 };
                canvas.Children.Add(l);
                var name = Label(m.Text, x + 4, lineTop + 2);
                name.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                if (x + 4 + name.DesiredSize.Width > plotLeft + plotWidth) Canvas.SetLeft(name, x - 4 - name.DesiredSize.Width);
                Ui.Ref(name, TextBlock.ForegroundProperty, "Text");
                canvas.Children.Add(name);
            }

            // Time axis: start, middle, end.
            string hm = CultureInfo.CurrentCulture.DateTimeFormat.ShortTimePattern;
            string fmt = shortTimes ? "T" : span > 2 * 86400 ? "ddd d MMM " + hm : "ddd " + hm;
            canvas.Children.Add(Label(from.ToString(fmt, CultureInfo.CurrentCulture), plotLeft, barBottom + 3));
            canvas.Children.Add(Label(from.AddSeconds(span / 2).ToString(fmt, CultureInfo.CurrentCulture), plotLeft + plotWidth / 2 - 30, barBottom + 3));
            canvas.Children.Add(Label(to.ToString(fmt, CultureInfo.CurrentCulture), plotLeft + plotWidth, barBottom + 3, true));

            cursor.Y1 = lineTop; cursor.Y2 = barBottom;
            canvas.Children.Add(cursor);
            canvas.Children.Add(tip);
        }

        void OnMove(object sender, MouseEventArgs e)
        {
            if (buckets.Count == 0 || plotWidth <= 0) return;
            Point p = e.GetPosition(canvas);
            int i = (int)Math.Floor((p.X - plotLeft) / plotWidth * buckets.Count);
            if (i < 0 || i >= buckets.Count) { cursor.Visibility = Visibility.Collapsed; tip.Visibility = Visibility.Collapsed; return; }
            var b = buckets[i];
            double x = plotLeft + plotWidth * (i + 0.5) / buckets.Count;
            cursor.X1 = cursor.X2 = x;
            cursor.Visibility = Visibility.Visible;

            string hm = CultureInfo.CurrentCulture.DateTimeFormat.ShortTimePattern;
            string fmt = shortTimes ? "T" : "ddd d MMM " + hm;
            var lines = new List<string> { b.Start.ToString(fmt, CultureInfo.CurrentCulture) + " – " + b.End.ToString(shortTimes ? "T" : hm, CultureInfo.CurrentCulture) };
            if (!b.HasData) lines.Add("Not monitored");
            else
            {
                lines.Add("Download " + NetActivity.Rate(b.RxBps) + " · upload " + NetActivity.Rate(b.TxBps));
                if (showBlips) lines.Add(b.Blips == 0 ? "No blips" : b.Blips == 1 ? "1 short blip" : b.Blips + " short blips");
                lines.Add(b.New.ToString("N0", CultureInfo.CurrentCulture) + " new connections");
                foreach (var kv in b.NewByApp.OrderByDescending(kv => kv.Value).Take(5)) lines.Add("   " + kv.Key + ": " + kv.Value.ToString("N0", CultureInfo.CurrentCulture));
            }
            foreach (var d in drops.Where(d => d.Start < b.End && d.End >= b.Start))
                lines.Add("Drop at " + d.Start.ToString("T", CultureInfo.CurrentCulture) + " for " + EventAnalyzer.Duration(TimeSpan.FromSeconds(Math.Max(1, Math.Round(d.Seconds)))) + " (" + NetMonitorReport.CauseTitle(d.Cause, d.Wireless).ToLowerInvariant() + ")");
            foreach (var mk in marks.Where(x => x.Time >= b.Start && x.Time < b.End))
                lines.Add("Your change at " + mk.Time.ToString("t", CultureInfo.CurrentCulture) + ": " + mk.Text);
            tipText.Text = string.Join("\n", lines);
            tip.Visibility = Visibility.Visible;
            tip.Measure(new Size(tip.MaxWidth, double.PositiveInfinity));
            double left = x + 12;
            if (left + tip.DesiredSize.Width > canvas.ActualWidth) left = x - 12 - tip.DesiredSize.Width;
            Canvas.SetLeft(tip, Math.Max(0, left));
            Canvas.SetTop(tip, Math.Max(0, Math.Min(p.Y - 10, canvas.ActualHeight - tip.DesiredSize.Height)));
        }
    }
}
