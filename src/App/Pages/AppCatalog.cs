using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace TweakBench.App
{
    /// <summary>Shared only by the two app lists. Each row grows to fit its own longest description.</summary>
    internal sealed class AppCatalog : Panel
    {
        const double MinColumn = 300;

        protected override Size MeasureOverride(Size available)
        {
            double width = double.IsInfinity(available.Width) ? MinColumn : available.Width;
            return new Size(width, LayoutRows(width, false));
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            LayoutRows(finalSize.Width, true);
            return finalSize;
        }

        double LayoutRows(double width, bool arrange)
        {
            // Preserve catalog and keyboard order across resizes. Filtered items leave no holes.
            var items = InternalChildren.Cast<UIElement>().Where(c => c.Visibility != Visibility.Collapsed).ToArray();
            int columns = Math.Max(1, (int)(width / MinColumn));
            double cell = width / columns, y = 0;
            for (int start = 0; start < items.Length; start += columns)
            {
                int end = Math.Min(items.Length, start + columns);
                double height = 0;
                for (int i = start; i < end; i++)
                {
                    if (!arrange) items[i].Measure(new Size(cell, double.PositiveInfinity));
                    height = Math.Max(height, items[i].DesiredSize.Height);
                }
                if (arrange)
                    for (int i = start; i < end; i++)
                        items[i].Arrange(new Rect((i - start) * cell, y, cell, height));
                y += height;
            }
            return y;
        }

        public static Border Group(string title, string blurb, IEnumerable<UIElement> items)
        {
            var panel = new StackPanel();
            var heading = Ui.Heading(title);
            heading.Margin = new Thickness(12, 0, 12, 4);
            panel.Children.Add(heading);
            if (!string.IsNullOrEmpty(blurb))
            {
                var advice = Ui.Para(blurb);
                advice.Margin = new Thickness(12, 0, 12, 6);
                panel.Children.Add(advice);
            }
            var grid = new AppCatalog();
            foreach (var item in items) grid.Children.Add(item);
            panel.Children.Add(grid);
            var card = Ui.Card(panel);
            card.Padding = new Thickness(6, 8, 6, 4);
            card.Margin = new Thickness(0, 0, 0, 10);
            return card;
        }

        public static Border Choice(out CheckBox box, string name, string description, string package, ContentControl status, string guidance = null)
        {
            var line = new DockPanel();
            status.Focusable = status.IsTabStop = false;
            status.Margin = new Thickness(6, 0, 0, 0);
            status.VerticalAlignment = VerticalAlignment.Top;
            DockPanel.SetDock(status, Dock.Right);
            line.Children.Add(status);
            line.Children.Add(Ui.Text(name, null, true, 14, true));
            var label = new StackPanel();
            label.Children.Add(line);
            label.Children.Add(Ui.Para(description, null, 12.5));
            if (guidance != null) label.Children.Add(Ui.Para(guidance, "Muted", 12));

            box = Ui.Style(new CheckBox { Content = label, ToolTip = package }, "AppChoice");
            ToolTipService.SetShowOnDisabled(box, true);
            AutomationProperties.SetName(box, name);
            AutomationProperties.SetHelpText(box, description + (guidance == null ? "" : " " + guidance) + " " + package);
            var border = new Border { Child = box, Margin = new Thickness(5, 0, 5, 0), BorderThickness = new Thickness(0, 1, 0, 0) };
            Ui.Ref(border, Border.BorderBrushProperty, "Border");
            return border;
        }

        public static Border Toolbar(params UIElement[] items)
        {
            var card = ToolsUi.Toolbar(items);
            card.Padding = new Thickness(12, 5, 0, 5);
            card.Margin = new Thickness(0, 0, 0, 10);
            return card;
        }
    }
}
