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
    /// The resource timeline: up to five charts on one time axis (never one chart with two scales). Graphics card power as a line per card; then
    /// processor, graphics load, memory and (when recorded) network use as bars stacked by app (the five apps that mattered most in their own colours, the rest as
    /// Other). Hovering shows that moment's numbers; clicking picks it for the details below. Colours come from the theme.
    /// </summary>
    public sealed class ResourceChart
    {
        const double PowerHeight = 90, BarHeight = 80, Gap = 26, AxisHeight = 18, TitleHeight = 18;
        static readonly string[] SeriesKeys = { "Series1", "Series2", "Series3", "Series4", "Series5" };
        /// <summary>Cards get colours of their own, so a card is never mistaken for an app.</summary>
        static readonly string[] CardKeys = { "Accent", "Warn", "Good", "Info" };

        readonly List<ResourceBucket> buckets;
        readonly List<string> cards, apps;
        readonly Dictionary<string, string> appNames;
        readonly bool shortTimes;
        readonly Action<int> picked;
        readonly Canvas canvas = new Canvas { ClipToBounds = true, Background = Brushes.Transparent, Cursor = Cursors.Hand };
        readonly Line cursor = new Line { StrokeThickness = 1, IsHitTestVisible = false, Visibility = Visibility.Collapsed };
        readonly Rectangle selection = new Rectangle { IsHitTestVisible = false, Opacity = 0.18, Visibility = Visibility.Collapsed };
        readonly Border tip = new Border { Padding = new Thickness(10, 7, 10, 7), CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1), IsHitTestVisible = false, Visibility = Visibility.Collapsed, MaxWidth = 360 };
        readonly TextBlock tipText = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12 };
        readonly double powerHeight;
        readonly bool hasNet;
        double plotLeft = 52, plotWidth, top, bottom;
        int selected = -1;
        public readonly FrameworkElement Root;

        /// <param name="palette">App keys in colour order (the five that mattered most).</param>
        /// <param name="picked">Called with the bucket index when a bar is clicked.</param>
        public ResourceChart(List<ResourceBucket> buckets, List<string> cards, List<string> palette, Dictionary<string, string> appNames, bool shortTimes, Action<int> picked)
        {
            this.buckets = buckets ?? new List<ResourceBucket>();
            this.cards = (cards ?? new List<string>()).Where(c => this.buckets.Any(b => b.Watts.ContainsKey(c))).ToList();
            apps = (palette ?? new List<string>()).Take(SeriesKeys.Length).ToList();
            this.appNames = appNames ?? new Dictionary<string, string>();
            this.shortTimes = shortTimes;
            this.picked = picked;
            powerHeight = this.cards.Count > 0 ? PowerHeight : 0;
            hasNet = this.buckets.Any(b => b.HasNet);   // recordings before 1.21.0 have no network numbers
            int lanes = hasNet ? 4 : 3;

            var stack = new StackPanel();
            stack.Children.Add(Legend());
            canvas.Height = (powerHeight > 0 ? TitleHeight + powerHeight + Gap : 0) + lanes * (TitleHeight + BarHeight) + (lanes - 1) * Gap + AxisHeight;
            canvas.SizeChanged += (s, e) => Draw();
            canvas.MouseMove += OnMove;
            canvas.MouseLeave += (s, e) => { cursor.Visibility = Visibility.Collapsed; tip.Visibility = Visibility.Collapsed; };
            canvas.MouseLeftButtonUp += OnClick;
            Ui.Ref(cursor, Shape.StrokeProperty, "Muted");
            Ui.Ref(selection, Shape.FillProperty, "Accent");
            Ui.Ref(tip, Border.BackgroundProperty, "Card2");
            Ui.Ref(tip, Border.BorderBrushProperty, "Border");
            Ui.Ref(tipText, TextBlock.ForegroundProperty, "Text");
            tip.Child = tipText;
            stack.Children.Add(canvas);
            Root = stack;
        }

        string NameOf(string key) { string n; return appNames.TryGetValue(key, out n) ? n : key; }

        FrameworkElement Legend()
        {
            var wrap = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
            for (int i = 0; i < cards.Count && i < CardKeys.Length; i++) wrap.Children.Add(Key(CardKeys[i], ResourceNames.ShortGpu(cards[i]) + " power", true));
            for (int i = 0; i < apps.Count; i++) wrap.Children.Add(Key(SeriesKeys[i], NameOf(apps[i]), false));
            wrap.Children.Add(Key("SeriesOther", "Other apps", false));
            return wrap;
        }

        static FrameworkElement Key(string brush, string label, bool line)
        {
            var swatch = new Border { Width = line ? 14 : 10, Height = line ? 3 : 10, CornerRadius = new CornerRadius(line ? 1 : 3), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) };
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

        void Frame(string title, double laneTop, double laneBottom, string maxText)
        {
            canvas.Children.Add(Label(title, plotLeft, laneTop - TitleHeight));
            canvas.Children.Add(Rule(plotLeft, laneTop + 0.5, plotLeft + plotWidth, laneTop + 0.5, "Border"));
            canvas.Children.Add(Rule(plotLeft, laneBottom + 0.5, plotLeft + plotWidth, laneBottom + 0.5, "Border"));
            canvas.Children.Add(Label(maxText, plotLeft - 6, laneTop - 7, true));
            canvas.Children.Add(Label("0", plotLeft - 6, laneBottom - 7, true));
        }

        void Draw()
        {
            canvas.Children.Clear();
            double width = canvas.ActualWidth;
            if (width < 120 || buckets.Count == 0) return;
            plotWidth = width - plotLeft - 4;
            DateTime from = buckets[0].Start, to = buckets[buckets.Count - 1].End;
            double span = Math.Max(1, (to - from).TotalSeconds);
            double slot = plotWidth / buckets.Count;
            double gap = slot >= 6 ? 2 : slot >= 3 ? 1 : 0;
            double y = TitleHeight;
            top = y;

            // ---- card power: one line per card, the peak second as a faint band above the average
            if (powerHeight > 0)
            {
                double maxW = Math.Max(50, buckets.Max(b => b.PeakWatts.Values.DefaultIfEmpty(0).Max()));
                maxW = Math.Ceiling(maxW / 50) * 50;
                double laneBottom = y + powerHeight;
                Frame("Graphics card power (watts, average with the highest second shaded)", y, laneBottom, maxW.ToString("N0", CultureInfo.CurrentCulture));
                for (int c = 0; c < cards.Count && c < CardKeys.Length; c++)
                {
                    string card = cards[c], brush = CardKeys[c];
                    var segment = new PointCollection();
                    Action flush = () =>
                    {
                        if (segment.Count == 0) return;
                        var p = new Polyline { Points = segment, StrokeThickness = 2, StrokeLineJoin = PenLineJoin.Round, IsHitTestVisible = false };
                        Ui.Ref(p, Shape.StrokeProperty, brush);
                        canvas.Children.Add(p);
                        segment = new PointCollection();
                    };
                    for (int i = 0; i < buckets.Count; i++)
                    {
                        var b = buckets[i];
                        double w, peak;
                        if (!b.HasData || !b.Watts.TryGetValue(card, out w)) { flush(); continue; }
                        double x = plotLeft + slot * (i + 0.5);
                        double yAvg = laneBottom - powerHeight * Math.Min(1, w / maxW);
                        if (b.PeakWatts.TryGetValue(card, out peak) && peak > w + 1)
                        {
                            double yPeak = laneBottom - powerHeight * Math.Min(1, peak / maxW);
                            var band = new Rectangle { Width = Math.Max(1, slot - gap), Height = Math.Max(1, yAvg - yPeak), Opacity = 0.25, IsHitTestVisible = false };
                            Ui.Ref(band, Shape.FillProperty, brush);
                            Canvas.SetLeft(band, plotLeft + slot * i + gap / 2); Canvas.SetTop(band, yPeak);
                            canvas.Children.Add(band);
                        }
                        segment.Add(new Point(x, yAvg));
                    }
                    flush();
                }
                y = laneBottom + Gap + TitleHeight;
            }

            // ---- the lanes stacked by app
            double maxGpu = Math.Max(100, buckets.Max(b => b.Apps.Values.Sum(a => a.Gpu)));
            double maxMem = Math.Max(1024, buckets.Max(b => Math.Max(b.MemTotalMb, b.MemUsedMb)));
            Stacked("Processor (% of all cores), by app", y, 100, b => b.Cpu, a => a.Cpu, "100%");
            y += BarHeight + Gap + TitleHeight;
            Stacked("Graphics load by app (each card counts up to 100%)", y, maxGpu, b => b.Apps.Values.Sum(a => a.Gpu), a => a.Gpu, Math.Round(maxGpu).ToString("0", CultureInfo.CurrentCulture) + "%");
            y += BarHeight + Gap + TitleHeight;
            Stacked("Memory in use, by app", y, maxMem, b => b.MemUsedMb, a => a.MemMb, ResourceTimeline.Gb(maxMem));
            y += BarHeight;
            if (hasNet)
            {
                // Traffic between programs on this PC never reaches an adapter, so the apps together can be above the adapters' total.
                Func<ResourceBucket, double> net = b => Math.Max(b.HasNet ? b.NetDown + b.NetUp : 0, b.Apps.Values.Sum(a => a.Net));
                double maxNet = Math.Max(10, buckets.Max(net));
                y += Gap + TitleHeight;
                Stacked("Network by app (Mbps, download and upload)", y, maxNet, net, a => a.Net, Math.Ceiling(maxNet).ToString("N0", CultureInfo.CurrentCulture));
                y += BarHeight;
            }
            bottom = y;

            // Time axis: start, middle, end.
            string hm = CultureInfo.CurrentCulture.DateTimeFormat.ShortTimePattern;
            string fmt = shortTimes ? "T" : span > 2 * 86400 ? "ddd d MMM " + hm : "ddd " + hm;
            canvas.Children.Add(Label(from.ToString(fmt, CultureInfo.CurrentCulture), plotLeft, y + 3));
            canvas.Children.Add(Label(from.AddSeconds(span / 2).ToString(fmt, CultureInfo.CurrentCulture), plotLeft + plotWidth / 2 - 30, y + 3));
            canvas.Children.Add(Label(to.ToString(fmt, CultureInfo.CurrentCulture), plotLeft + plotWidth, y + 3, true));

            cursor.Y1 = top; cursor.Y2 = bottom;
            selection.Height = bottom - top;
            Canvas.SetTop(selection, top);
            canvas.Children.Add(selection);
            canvas.Children.Add(cursor);
            canvas.Children.Add(tip);
            ShowSelection();
        }

        /// <summary>One lane of bars: the palette apps in their colours, then Other up to the lane's total.</summary>
        void Stacked(string title, double laneTop, double max, Func<ResourceBucket, double> total, Func<AppSpan, double> value, string maxText)
        {
            double laneBottom = laneTop + BarHeight;
            Frame(title, laneTop, laneBottom, maxText);
            double slot = plotWidth / buckets.Count;
            double gap = slot >= 6 ? 2 : slot >= 3 ? 1 : 0;
            for (int i = 0; i < buckets.Count; i++)
            {
                var b = buckets[i];
                if (!b.HasData) continue;
                double x = plotLeft + slot * i + gap / 2, w = Math.Max(1, slot - gap), y = laneBottom;
                var parts = new List<Tuple<string, double>>();
                double sum = 0;
                for (int k = 0; k < apps.Count; k++)
                {
                    AppSpan a;
                    if (b.Apps.TryGetValue(apps[k], out a) && value(a) > 0) { parts.Add(Tuple.Create(SeriesKeys[k], value(a))); sum += value(a); }
                }
                double other = Math.Max(0, total(b) - sum);
                if (other > 0) parts.Add(Tuple.Create("SeriesOther", other));
                for (int k = 0; k < parts.Count; k++)
                {
                    double h = BarHeight * Math.Min(1, parts[k].Item2 / max);
                    if (y - h < laneTop) h = Math.Max(0, y - laneTop);
                    if (h <= 0) continue;
                    bool topSegment = k == parts.Count - 1;
                    double segGap = !topSegment && h > 3 && gap > 0 ? 1 : 0;
                    var r = new Rectangle { Width = w, Height = Math.Max(0.5, h - segGap), IsHitTestVisible = false, RadiusX = topSegment && w >= 6 ? 2 : 0, RadiusY = topSegment && w >= 6 ? 2 : 0 };
                    Ui.Ref(r, Shape.FillProperty, parts[k].Item1);
                    Canvas.SetLeft(r, x); Canvas.SetTop(r, y - h);
                    canvas.Children.Add(r);
                    y -= h;
                }
            }
        }

        int IndexAt(Point p)
        {
            if (buckets.Count == 0 || plotWidth <= 0) return -1;
            int i = (int)Math.Floor((p.X - plotLeft) / plotWidth * buckets.Count);
            return i < 0 || i >= buckets.Count ? -1 : i;
        }

        void OnClick(object sender, MouseButtonEventArgs e)
        {
            int i = IndexAt(e.GetPosition(canvas));
            if (i < 0 || !buckets[i].HasData) return;
            Select(i);
            if (picked != null) picked(i);
        }

        /// <summary>Marks a bucket as picked (also used when a busiest moment is chosen below the chart).</summary>
        public void Select(int i)
        {
            selected = i;
            ShowSelection();
        }

        void ShowSelection()
        {
            if (selected < 0 || selected >= buckets.Count || plotWidth <= 0) { selection.Visibility = Visibility.Collapsed; return; }
            double slot = plotWidth / buckets.Count;
            selection.Width = Math.Max(3, slot);
            Canvas.SetLeft(selection, plotLeft + slot * selected - Math.Max(0, (3 - slot) / 2));
            selection.Visibility = Visibility.Visible;
        }

        void OnMove(object sender, MouseEventArgs e)
        {
            Point p = e.GetPosition(canvas);
            int i = IndexAt(p);
            if (i < 0) { cursor.Visibility = Visibility.Collapsed; tip.Visibility = Visibility.Collapsed; return; }
            var b = buckets[i];
            double x = plotLeft + plotWidth * (i + 0.5) / buckets.Count;
            cursor.X1 = cursor.X2 = x;
            cursor.Visibility = Visibility.Visible;

            string hm = CultureInfo.CurrentCulture.DateTimeFormat.ShortTimePattern;
            string fmt = shortTimes ? "T" : "ddd d MMM " + hm;
            var lines = new List<string> { b.Start.ToString(fmt, CultureInfo.CurrentCulture) + " – " + b.End.ToString(shortTimes ? "T" : hm, CultureInfo.CurrentCulture) };
            if (!b.HasData) lines.Add("Not recorded (the PC slept, was off, or the recorder was off)");
            else
            {
                foreach (string card in cards)
                {
                    double w, peak, util;
                    if (!b.Watts.TryGetValue(card, out w)) continue;
                    b.PeakWatts.TryGetValue(card, out peak);
                    lines.Add(ResourceNames.ShortGpu(card) + ": " + ResourceTimeline.W(w) + (peak > w + 5 ? ", up to " + ResourceTimeline.W(peak) : "") + (b.Util.TryGetValue(card, out util) ? ", load " + ResourceTimeline.Pct(util) : ""));
                }
                lines.Add("Processor " + ResourceTimeline.Pct(b.Cpu) + " · memory " + ResourceTimeline.Gb(b.MemUsedMb) + (b.HasNet ? " · " + ResourceTimeline.NetText(b.NetDown, b.NetUp) : ""));
                foreach (var a in b.Apps.Values.Where(a => a.Cpu >= 1 || a.Gpu >= 5 || a.Net >= 20).OrderByDescending(a => Math.Max(a.Cpu * 2, Math.Max(a.Gpu, Math.Min(100, a.Net / 5)))).Take(5))
                {
                    var parts = new List<string>();
                    if (a.Cpu >= 0.5) parts.Add("processor " + ResourceTimeline.Pct(a.Cpu));
                    if (a.Gpu >= 1) parts.Add("graphics " + ResourceTimeline.Pct(a.Gpu) + (a.Card.Length > 0 ? " on " + a.Card : ""));
                    if (a.Net >= 1) parts.Add("network " + ResourceTimeline.Mbps(a.Net));
                    lines.Add("   " + a.Name + ": " + string.Join(", ", parts));
                }
                lines.Add("Click for every app at this time");
            }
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
