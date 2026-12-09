using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace TillerApp
{
    /// <summary>
    /// Calendar page (same as the website): a month with the time of each day; a click on a day opens it as a
    /// timeline (one row per hour), each entry drawn from its start to its end. A click on an entry opens the
    /// entry dialog (start, end, comment).
    /// </summary>
    public partial class MainWindow
    {
        /// <summary>Height of an hour in the day view, in px.</summary>
        const double CalHour = 48;
        /// <summary>Width of the hour labels in the day view.</summary>
        const double CalLabelWidth = 62;
        /// <summary>Projects listed in a day of the month (the others: "+N").</summary>
        const int CalMaxLines = 3;

        /// <summary>First day of the month shown.</summary>
        DateTime calMonth = Stats.StartOfMonth(DateTime.Today);
        /// <summary>Day shown as a timeline; null = the month.</summary>
        DateTime? calDay;
        /// <summary>Scroll of the view shown, kept when it is redrawn (sync, running entry, edit).</summary>
        ScrollViewer calScroll;
        string calScrollKey;

        class CalBlock
        {
            public TimeEntry Entry;
            /// <summary>Start and end in the day, in hours (0–24).</summary>
            public double Top, Bottom;
            /// <summary>Started the day before / goes on the next day.</summary>
            public bool Before, After;
            public double Seconds;
            /// <summary>Column among overlapping entries (should not happen, but stays readable).</summary>
            public int Col, Cols = 1;
        }

        void RefreshCalendar()
        {
            if (calDay == null) BuildCalendarMonth();
            else BuildCalendarDay(calDay.Value);
        }

        void CalToday_Click(object sender, RoutedEventArgs e)
        {
            if (calDay != null) calDay = DateTime.Today;
            else calMonth = Stats.StartOfMonth(DateTime.Today);
            RefreshCalendar();
        }

        void CalPrev_Click(object sender, RoutedEventArgs e) => CalShift(-1);
        void CalNext_Click(object sender, RoutedEventArgs e) => CalShift(+1);

        void CalShift(int n)
        {
            if (calDay != null) calDay = calDay.Value.AddDays(n);
            else calMonth = calMonth.AddMonths(n);
            RefreshCalendar();
        }

        void CalBack_Click(object sender, RoutedEventArgs e)
        {
            if (calDay != null) calMonth = Stats.StartOfMonth(calDay.Value);
            calDay = null;
            RefreshCalendar();
        }

        void OpenCalendarDay(DateTime day)
        {
            calDay = day.Date;
            RefreshCalendar();
        }

        /// <summary>"mercredi 9 décembre" -> "Mercredi 9 décembre".</summary>
        static string Cap(string s) => string.IsNullOrEmpty(s) ? s : char.ToUpper(s[0], Loc.Culture) + s.Substring(1);

        static T AddAt<T>(Grid grid, T element, int row, int col) where T : UIElement
        {
            Grid.SetRow(element, row);
            Grid.SetColumn(element, col);
            grid.Children.Add(element);
            return element;
        }

        Border CalCard(UIElement child)
        {
            var card = new Border { Child = child };
            card.Style = (Style)FindResource("Card");
            return card;
        }

        /// <summary>A scroll viewer that keeps its position when the same view is drawn again.</summary>
        ScrollViewer CalScroll(UIElement content, string key, double initialOffset)
        {
            var scroll = new ScrollViewer { Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            double offset = key == calScrollKey && calScroll != null ? calScroll.VerticalOffset : initialOffset;
            scroll.Loaded += (s, e) => scroll.ScrollToVerticalOffset(offset);
            calScroll = scroll;
            calScrollKey = key;
            return scroll;
        }

        // ============================================================ month

        void BuildCalendarMonth()
        {
            var now = DateTime.Now;
            var first = Stats.StartOfWeek(calMonth);
            var end = Stats.StartOfWeek(calMonth.AddMonths(1).AddDays(-1)).AddDays(7); // Monday after the last week

            // seconds per day and project
            var byDay = new Dictionary<DateTime, Dictionary<string, double>>();
            foreach (var c in Stats.Split(app.Store.Data.Entries, first, end, now))
            {
                if (!byDay.TryGetValue(c.Day, out var day)) byDay[c.Day] = day = new Dictionary<string, double>();
                day.TryGetValue(c.ProjectId ?? "", out var s);
                day[c.ProjectId ?? ""] = s + c.Seconds;
            }

            CalBackButton.Visibility = Visibility.Collapsed;
            CalTitle.Text = Loc.T("NavCalendar");
            CalLabel.Visibility = Visibility.Visible;
            CalLabel.Text = Cap(calMonth.ToString("MMMM yyyy", Loc.Culture));
            CalPrevButton.ToolTip = Loc.T("CalPrevMonth");
            CalNextButton.ToolTip = Loc.T("CalNextMonth");
            double monthSeconds = byDay.Where(kv => kv.Key.Year == calMonth.Year && kv.Key.Month == calMonth.Month)
                .Sum(kv => kv.Value.Values.Sum());
            CalTotalText.Text = monthSeconds > 0 ? Loc.F("CalMonthTotalFmt", Fmt.Long(TimeSpan.FromSeconds(monthSeconds))) : "";

            var grid = new Grid();
            for (int i = 0; i < 7; i++) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(70) }); // week total
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var names = Loc.Culture.DateTimeFormat.AbbreviatedDayNames; // Sunday first
            for (int i = 0; i < 7; i++)
                AddAt(grid, new TextBlock { Text = Cap(names[(i + 1) % 7]), FontSize = 12, Opacity = 0.6, Margin = new Thickness(11, 0, 0, 4) }, 0, i);
            AddAt(grid, new TextBlock
            {
                Text = Loc.T("CalWeek"), FontSize = 12, Opacity = 0.6,
                HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 0, 8, 4)
            }, 0, 7);

            int row = 1;
            for (var week = first; week < end; week = week.AddDays(7), row++)
            {
                // the weeks share the height of the page (like the columns share its width)
                grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
                double weekSeconds = 0;
                for (int i = 0; i < 7; i++)
                {
                    var day = week.AddDays(i);
                    byDay.TryGetValue(day, out var projects);
                    double total = projects?.Values.Sum() ?? 0;
                    weekSeconds += total;
                    AddAt(grid, CalendarCell(day, projects, total), row, i);
                }
                AddAt(grid, new TextBlock
                {
                    Text = weekSeconds > 0 ? Fmt.Short(TimeSpan.FromSeconds(weekSeconds)) : "",
                    FontWeight = FontWeights.SemiBold, Opacity = 0.8,
                    HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, 8, 0)
                }, row, 7);
            }

            var card = CalCard(grid);
            card.Padding = new Thickness(7);
            card.Margin = new Thickness(0, 0, 20, 0);
            CalendarBody.Content = card;
        }

        Border CalendarCell(DateTime day, Dictionary<string, double> projects, double total)
        {
            bool outside = day.Month != calMonth.Month;
            bool today = day == DateTime.Today;

            var panel = new StackPanel();
            var number = new TextBlock
            {
                Text = day.Day.ToString(Loc.Culture), FontSize = 13,
                Opacity = today ? 1 : 0.75, FontWeight = today ? FontWeights.Bold : FontWeights.Normal
            };
            if (today) number.SetResourceReference(TextBlock.ForegroundProperty, "AccentTextFillColorPrimaryBrush");
            panel.Children.Add(number);

            var tip = new List<string>
            {
                Cap(day.ToString("dddd d MMMM", Loc.Culture)) + (total > 0 ? " : " + Fmt.Long(TimeSpan.FromSeconds(total)) : "")
            };
            if (total > 0)
            {
                panel.Children.Add(new TextBlock
                {
                    Text = Fmt.Short(TimeSpan.FromSeconds(total)), FontSize = 17, FontWeight = FontWeights.SemiBold,
                    Margin = new Thickness(0, 1, 0, 3)
                });
                var list = projects.OrderByDescending(kv => kv.Value).ToList();
                foreach (var kv in list.Take(CalMaxLines))
                {
                    var p = app.Store.Find(kv.Key);
                    var line = new DockPanel { Margin = new Thickness(0, 1, 0, 1) };
                    var dot = new Ellipse
                    {
                        Width = 7, Height = 7, Fill = Ui.BrushOf(p?.Color),
                        Margin = new Thickness(0, 0, 5, 0), VerticalAlignment = VerticalAlignment.Center
                    };
                    DockPanel.SetDock(dot, Dock.Left);
                    line.Children.Add(dot);
                    var duration = new TextBlock
                    {
                        Text = Fmt.Short(TimeSpan.FromSeconds(kv.Value)), FontSize = 12, Opacity = 0.6,
                        Margin = new Thickness(4, 0, 0, 0)
                    };
                    DockPanel.SetDock(duration, Dock.Right);
                    line.Children.Add(duration);
                    line.Children.Add(new TextBlock
                    {
                        Text = p?.Name ?? "?", FontSize = 12, Opacity = 0.85, TextTrimming = TextTrimming.CharacterEllipsis
                    });
                    panel.Children.Add(line);
                }
                if (list.Count > CalMaxLines)
                    panel.Children.Add(new TextBlock { Text = Loc.F("CalMoreFmt", list.Count - CalMaxLines), FontSize = 11, Opacity = 0.55 });
                foreach (var kv in list)
                    tip.Add((app.Store.FullName(app.Store.Find(kv.Key)) ?? "?") + " : " + Fmt.Short(TimeSpan.FromSeconds(kv.Value)));
            }

            var cell = new Border
            {
                Child = panel,
                MinHeight = 60,
                ClipToBounds = true, // small window: the project lines that do not fit are cut
                Padding = new Thickness(8, 6, 8, 8),
                Margin = new Thickness(3),
                CornerRadius = new CornerRadius(8),
                BorderThickness = new Thickness(today ? 1.5 : 1),
                Cursor = Cursors.Hand,
                ToolTip = string.Join("\n", tip),
                Opacity = outside ? 0.45 : 1,
            };
            cell.SetResourceReference(Border.BorderBrushProperty, today ? "AccentFillColorDefaultBrush" : "CardStrokeColorDefaultBrush");
            void Normal()
            {
                if (total > 0) cell.SetResourceReference(Border.BackgroundProperty, "ControlFillColorDefaultBrush");
                else cell.Background = Brushes.Transparent; // still clickable
            }
            Normal();
            cell.MouseEnter += (s, e) => cell.SetResourceReference(Border.BackgroundProperty, "ControlFillColorSecondaryBrush");
            cell.MouseLeave += (s, e) => Normal();
            cell.MouseLeftButtonUp += (s, e) => OpenCalendarDay(day);
            return cell;
        }

        // ============================================================ day

        void BuildCalendarDay(DateTime day)
        {
            var now = DateTime.Now;
            var dayEnd = day.AddDays(1);

            CalBackButton.Visibility = Visibility.Visible;
            CalTitle.Text = Cap(day.ToString("dddd d MMMM yyyy", Loc.Culture));
            CalLabel.Visibility = Visibility.Collapsed;
            CalTotalText.Text = "";
            CalPrevButton.ToolTip = Loc.T("CalPrevDay");
            CalNextButton.ToolTip = Loc.T("CalNextDay");

            // position in the day from the clock time: a day with a clock change still shows 0–24
            double HourOf(DateTime t) => t >= dayEnd ? 24 : t.TimeOfDay.TotalHours;

            var blocks = app.Store.Data.Entries
                .Where(e => e.Start < dayEnd && (e.End ?? now) > day)
                .Select(e =>
                {
                    var end = e.End ?? now;
                    var s = e.Start > day ? e.Start : day;
                    var f = end < dayEnd ? end : dayEnd;
                    return new CalBlock
                    {
                        Entry = e,
                        Top = HourOf(s),
                        Bottom = Math.Max(HourOf(f), HourOf(s)),
                        Before = e.Start < day,
                        After = end > dayEnd,
                        Seconds = (f - s).TotalSeconds,
                    };
                })
                .OrderBy(b => b.Top).ThenByDescending(b => b.Bottom)
                .ToList();

            // side by side when entries overlap: greedy columns inside each group of overlapping entries
            var group = new List<CalBlock>();
            double groupEnd = -1;
            void CloseGroup()
            {
                int cols = group.Max(g => g.Col) + 1;
                foreach (var g in group) g.Cols = cols;
            }
            foreach (var b in blocks)
            {
                if (group.Count > 0 && b.Top >= groupEnd)
                {
                    CloseGroup();
                    group.Clear();
                }
                var used = new HashSet<int>(group.Where(g => g.Bottom > b.Top).Select(g => g.Col));
                int col = 0;
                while (used.Contains(col)) col++;
                b.Col = col;
                group.Add(b);
                groupEnd = Math.Max(groupEnd, b.Bottom);
            }
            if (group.Count > 0) CloseGroup();

            // hour lines and labels
            var timeline = new Grid { Height = 24 * CalHour, Margin = new Thickness(0, 10, 12, 10) };
            for (int h = 0; h < 24; h++)
            {
                var line = new Border
                {
                    Height = 1, VerticalAlignment = VerticalAlignment.Top,
                    Margin = new Thickness(CalLabelWidth, h * CalHour, 0, 0)
                };
                line.SetResourceReference(Border.BackgroundProperty, "CardStrokeColorDefaultBrush");
                timeline.Children.Add(line);
                timeline.Children.Add(new TextBlock
                {
                    Text = $"{h:00}:00", FontSize = 11, Opacity = 0.55, Width = 52, TextAlignment = TextAlignment.Right,
                    HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
                    Margin = new Thickness(0, h == 0 ? 0 : h * CalHour - 8, 0, 0)
                });
            }

            // the entries, at the height of their start and as tall as their duration
            var lane = new Canvas { Margin = new Thickness(CalLabelWidth, 0, 0, 0) };
            timeline.Children.Add(lane);
            var placed = new List<(Border El, CalBlock B)>();
            foreach (var b in blocks)
            {
                var el = CalendarBlock(b);
                Canvas.SetTop(el, b.Top * CalHour + 1);
                lane.Children.Add(el);
                placed.Add((el, b));
            }
            lane.SizeChanged += (s, e) =>
            {
                double w = lane.ActualWidth;
                foreach (var (el, b) in placed)
                {
                    double cw = w / b.Cols;
                    Canvas.SetLeft(el, b.Col * cw + 2);
                    el.Width = Math.Max(4, cw - 4);
                }
            };

            // now, on today
            if (day == DateTime.Today)
            {
                double y = HourOf(now) * CalHour;
                var nowLine = new Border
                {
                    Height = 2, VerticalAlignment = VerticalAlignment.Top, IsHitTestVisible = false,
                    Margin = new Thickness(CalLabelWidth - 4, y - 1, 0, 0)
                };
                nowLine.SetResourceReference(Border.BackgroundProperty, "SystemFillColorCriticalBrush");
                timeline.Children.Add(nowLine);
                var nowDot = new Ellipse
                {
                    Width = 10, Height = 10, IsHitTestVisible = false,
                    HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
                    Margin = new Thickness(CalLabelWidth - 9, y - 5, 0, 0)
                };
                nowDot.SetResourceReference(Shape.FillProperty, "SystemFillColorCriticalBrush");
                timeline.Children.Add(nowDot);
            }

            // opens on the first entry (or 8:00); keeps its scroll when redrawn
            double firstHour = blocks.Count > 0 ? Math.Min(blocks[0].Top, 8) : 8;
            var timelineCard = CalCard(CalScroll(timeline, "day " + day.ToString("yyyy-MM-dd"), Math.Max(0, firstHour - 0.5) * CalHour));
            timelineCard.Padding = new Thickness(0, 0, 4, 0);
            timelineCard.Margin = new Thickness(0, 0, 12, 0);

            // total of the day, per project
            var summary = new StackPanel();
            summary.Children.Add(new TextBlock { Text = Loc.T("CalDayTotal"), FontSize = 12, Opacity = 0.6 });
            double totalSeconds = blocks.Sum(b => b.Seconds);
            summary.Children.Add(new TextBlock
            {
                Text = totalSeconds > 0 ? Fmt.Long(TimeSpan.FromSeconds(totalSeconds)) : "–",
                FontSize = 24, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 2, 0, 6)
            });
            if (blocks.Count == 0) summary.Children.Add(Ui.Caption(Loc.T("CalNoTime")));
            var perProject = blocks.GroupBy(b => b.Entry.ProjectId)
                .Select(g => (Id: g.Key, Seconds: g.Sum(b => b.Seconds)))
                .OrderByDescending(x => x.Seconds);
            foreach (var x in perProject)
            {
                var p = app.Store.Find(x.Id);
                var row = new DockPanel { Margin = new Thickness(0, 8, 0, 0) };
                var dot = new Ellipse
                {
                    Width = 10, Height = 10, Fill = Ui.BrushOf(p?.Color),
                    Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center
                };
                DockPanel.SetDock(dot, Dock.Left);
                row.Children.Add(dot);
                var value = new TextBlock
                {
                    Text = Fmt.Short(TimeSpan.FromSeconds(x.Seconds)), FontWeight = FontWeights.SemiBold,
                    Margin = new Thickness(8, 0, 0, 0)
                };
                DockPanel.SetDock(value, Dock.Right);
                row.Children.Add(value);
                row.Children.Add(new TextBlock { Text = app.Store.FullName(p) ?? "?", TextTrimming = TextTrimming.CharacterEllipsis });
                summary.Children.Add(row);
            }
            if (blocks.Count > 0)
            {
                var hint = Ui.Caption(Loc.T("CalEditHint"));
                hint.Margin = new Thickness(0, 16, 0, 0);
                summary.Children.Add(hint);
            }
            var summaryCard = CalCard(summary);
            summaryCard.VerticalAlignment = VerticalAlignment.Top;
            summaryCard.Margin = new Thickness(0, 0, 20, 0);

            var layout = new Grid();
            layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(280) });
            AddAt(layout, timelineCard, 0, 0);
            AddAt(layout, summaryCard, 0, 1);
            CalendarBody.Content = layout;
        }

        /// <summary>One entry in the day view: project colour on the left, name, times, duration and comment
        /// as far as its height allows (all of it in the tooltip). Click = edit.</summary>
        Border CalendarBlock(CalBlock b)
        {
            var e = b.Entry;
            var p = app.Store.Find(e.ProjectId);
            var color = Ui.ColorOf(p?.Color);
            double height = Math.Max(3, (b.Bottom - b.Top) * CalHour - 2);
            bool cut = b.Before || b.After;

            var fill = Color.FromArgb(0x4D, color.R, color.G, color.B);
            Brush background = new SolidColorBrush(fill);
            if (e.End == null) // running: stripes
            {
                var pale = Color.FromArgb(0x26, color.R, color.G, color.B);
                background = new LinearGradientBrush
                {
                    MappingMode = BrushMappingMode.Absolute,
                    StartPoint = new Point(0, 0),
                    EndPoint = new Point(11, 11),
                    SpreadMethod = GradientSpreadMethod.Repeat,
                    GradientStops = new GradientStopCollection
                    {
                        new GradientStop(fill, 0), new GradientStop(fill, 0.5),
                        new GradientStop(pale, 0.5), new GradientStop(pale, 1),
                    },
                };
            }

            string name = app.Store.FullName(p) ?? "?";
            string range = (b.Before ? "… " : "") + e.Start.ToString("HH:mm")
                + " – " + (e.End.HasValue ? e.End.Value.ToString("HH:mm") : Loc.T("RunningShort")) + (b.After ? " …" : "");
            string meta = range + " · " + Fmt.Short(TimeSpan.FromSeconds(b.Seconds));

            var el = new Border
            {
                Height = height,
                Background = background,
                BorderBrush = Ui.BrushOf(p?.Color),
                BorderThickness = new Thickness(4, 0, 0, 0),
                CornerRadius = new CornerRadius(cut ? 0 : height < 13 ? 3 : 6),
                Padding = new Thickness(8, height < 20 ? 0 : 3, 8, 0),
                Cursor = Cursors.Hand,
                ClipToBounds = true,
                ToolTip = string.Join("\n", new[]
                {
                    name,
                    e.Start.ToString("d MMM HH:mm:ss", Loc.Culture) + " – "
                        + (e.End.HasValue ? e.End.Value.ToString("d MMM HH:mm:ss", Loc.Culture) : Loc.T("RunningShort")),
                    Fmt.Long(TimeSpan.FromSeconds(b.Seconds)),
                    e.Note,
                }.Where(x => !string.IsNullOrEmpty(x))),
            };

            if (height >= 38)
            {
                var stack = new StackPanel();
                stack.Children.Add(new TextBlock { Text = name, FontSize = 13, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
                stack.Children.Add(new TextBlock { Text = meta, FontSize = 12, Opacity = 0.75, TextTrimming = TextTrimming.CharacterEllipsis });
                if (!string.IsNullOrEmpty(e.Note))
                    stack.Children.Add(new TextBlock { Text = e.Note, FontSize = 12, Opacity = 0.75, TextTrimming = TextTrimming.CharacterEllipsis });
                el.Child = stack;
            }
            else if (height >= 13) // one line
            {
                var text = new TextBlock
                {
                    FontSize = height < 20 ? 11 : 12, TextTrimming = TextTrimming.CharacterEllipsis,
                    VerticalAlignment = VerticalAlignment.Center
                };
                text.Inlines.Add(new Run(name) { FontWeight = FontWeights.SemiBold });
                var metaRun = new Run("   " + meta);
                metaRun.SetResourceReference(TextElement.ForegroundProperty, "TextFillColorSecondaryBrush");
                text.Inlines.Add(metaRun);
                el.Child = text;
            }
            // shorter: only the colour (the tooltip has the details)

            var id = e.Id;
            el.MouseEnter += (s, a) => el.Opacity = 0.8;
            el.MouseLeave += (s, a) => el.Opacity = 1;
            el.MouseLeftButtonUp += (s, a) => OpenEntryDialog(id);
            return el;
        }
    }
}
