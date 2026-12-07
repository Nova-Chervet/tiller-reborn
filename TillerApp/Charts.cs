using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace TillerApp
{
    public static class Ui
    {
        static readonly Dictionary<string, SolidColorBrush> cache = new Dictionary<string, SolidColorBrush>();

        public static Color ColorOf(string hex)
        {
            try { return (Color)ColorConverter.ConvertFromString(hex ?? "#90A4AE"); }
            catch { return Color.FromRgb(0x90, 0xA4, 0xAE); }
        }

        public static SolidColorBrush BrushOf(string hex)
        {
            hex = hex ?? "#90A4AE";
            if (!cache.TryGetValue(hex, out var b))
            {
                b = new SolidColorBrush(ColorOf(hex));
                b.Freeze();
                cache[hex] = b;
            }
            return b;
        }

        public static Color Darken(Color c, double factor) =>
            Color.FromRgb((byte)(c.R * factor), (byte)(c.G * factor), (byte)(c.B * factor));

        public static TextBlock Caption(string text) => new TextBlock
        {
            Text = text,
            Opacity = 0.6,
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap
        };
    }

    /// <summary>Small chart builders made of plain WPF elements (no chart library needed).</summary>
    public static class Charts
    {
        public class Bar
        {
            public string Label;
            public double Value;
            public Brush Brush;
            public string ValueText;
            /// <summary>0 = top level, 1 = project shown under its folder.</summary>
            public int Level;
            /// <summary>Folder row: label in bold.</summary>
            public bool IsGroup;
        }

        public class Segment
        {
            public double Value;
            public Brush Brush;
        }

        public class Column
        {
            public string Label;
            public string Tip;
            public bool Strong;
            public List<Segment> Segments = new List<Segment>();
            public double Total => Segments.Sum(s => s.Value);
        }

        /// <summary>One row per item: label, rounded bar proportional to the largest value, value text.</summary>
        public static UIElement HorizontalBars(IList<Bar> bars)
        {
            var panel = new StackPanel();
            double max = bars.Count == 0 ? 1 : Math.Max(bars.Max(b => b.Value), 1e-9);

            foreach (var b in bars)
            {
                var row = new Grid { Margin = new Thickness(0, 5, 0, 5) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(130) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(80) });

                var label = new TextBlock
                {
                    Text = b.Label,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    VerticalAlignment = VerticalAlignment.Center,
                    FontWeight = b.IsGroup ? FontWeights.SemiBold : FontWeights.Normal,
                    Margin = new Thickness(16 * b.Level, 0, 10, 0)
                };
                if (b.Level > 0) label.Opacity = 0.85;
                row.Children.Add(label);

                var track = new Grid { Height = 14, VerticalAlignment = VerticalAlignment.Center };
                track.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(b.Value, GridUnitType.Star) });
                track.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(max - b.Value, 0), GridUnitType.Star) });
                var bg = new Border { CornerRadius = new CornerRadius(7) };
                bg.SetResourceReference(Border.BackgroundProperty, "ControlFillColorSecondaryBrush");
                Grid.SetColumnSpan(bg, 2);
                track.Children.Add(bg);
                track.Children.Add(new Border { CornerRadius = new CornerRadius(7), Background = b.Brush, ToolTip = b.ValueText });
                Grid.SetColumn(track, 1);
                row.Children.Add(track);

                var value = new TextBlock
                {
                    Text = b.ValueText,
                    FontWeight = FontWeights.SemiBold,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    VerticalAlignment = VerticalAlignment.Center
                };
                Grid.SetColumn(value, 2);
                row.Children.Add(value);

                panel.Children.Add(row);
            }
            return panel;
        }

        /// <summary>Vertical stacked columns (one colour per project), with labels underneath.</summary>
        public static UIElement Columns(IList<Column> cols, double height, Func<int, bool> showLabel = null)
        {
            var grid = new Grid();
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(height) });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            double max = cols.Count == 0 ? 1 : Math.Max(cols.Max(c => c.Total), 1e-9);
            double gap = cols.Count > 20 ? 1.5 : 4;

            for (int i = 0; i < cols.Count; i++)
            {
                var col = cols[i];
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

                // transparent background so the whole column shows the tooltip
                var stack = new Grid { Margin = new Thickness(gap, 0, gap, 0), Background = Brushes.Transparent, ToolTip = col.Tip };
                double total = col.Total;
                stack.RowDefinitions.Add(new RowDefinition { Height = new GridLength(Math.Max(max - total, 0), GridUnitType.Star) });

                if (total <= 0)
                {
                    var baseLine = new Border { Height = 3, CornerRadius = new CornerRadius(1.5), VerticalAlignment = VerticalAlignment.Bottom };
                    baseLine.SetResourceReference(Border.BackgroundProperty, "ControlFillColorSecondaryBrush");
                    stack.Children.Add(baseLine);
                }
                else
                {
                    // first segment at the bottom: add rows top-down in reverse order
                    var segs = col.Segments.Where(s => s.Value > 0).ToList();
                    for (int k = segs.Count - 1; k >= 0; k--)
                    {
                        stack.RowDefinitions.Add(new RowDefinition { Height = new GridLength(segs[k].Value, GridUnitType.Star) });
                        var piece = new Border
                        {
                            Background = segs[k].Brush,
                            CornerRadius = k == segs.Count - 1 ? new CornerRadius(4, 4, 0, 0) : new CornerRadius(0)
                        };
                        Grid.SetRow(piece, stack.RowDefinitions.Count - 1);
                        stack.Children.Add(piece);
                    }
                }
                Grid.SetColumn(stack, i);
                grid.Children.Add(stack);

                if (showLabel == null || showLabel(i))
                {
                    var label = new TextBlock
                    {
                        Text = col.Label,
                        FontSize = 11,
                        Opacity = col.Strong ? 1 : 0.6,
                        FontWeight = col.Strong ? FontWeights.SemiBold : FontWeights.Normal,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        Margin = new Thickness(0, 6, 0, 0)
                    };
                    Grid.SetRow(label, 1);
                    Grid.SetColumn(label, i);
                    grid.Children.Add(label);
                }
            }
            return grid;
        }
    }
}
