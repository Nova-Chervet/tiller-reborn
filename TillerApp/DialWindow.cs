using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace TillerApp
{
    /// <summary>One entry of the dial ring: a project, a menu entry or a setting.</summary>
    public class DialItem
    {
        public string Id { get; set; }
        public string Name { get; set; }
        /// <summary>Text under the name; null = "Tap to start" (projects).</summary>
        public string Hint { get; set; }
        /// <summary>Drawn as an empty ring (used for the Settings entry).</summary>
        public bool Hollow { get; set; }
        /// <summary>Project colour (null = default grey).</summary>
        public Brush Brush { get; set; }
        /// <summary>Included in the "2 / 5" counter.</summary>
        public bool Counted { get; set; } = true;
        /// <summary>A folder of projects: drawn as a ring in its colour, a tap opens it.</summary>
        public bool Folder { get; set; }
    }

    /// <summary>Figures for the quick insights of a project (double tap on the dial).</summary>
    public class DialInsights
    {
        public string Name;
        public Brush Brush;
        /// <summary>Midnight of today.</summary>
        public DateTime Day;
        /// <summary>0 = Monday … 6 = Sunday.</summary>
        public int TodayIndex;
        /// <summary>Seconds on the project (Mine) and on all projects (All).</summary>
        public double TodayMine, TodayAll, WeekMine, WeekAll;
        public double[] DayMine = new double[7], DayAll = new double[7];
        /// <summary>Theoretical amounts of the project (hourly rates), today and this week; null = none or hidden.</summary>
        public string TodayMoney, WeekMoney;
        /// <summary>Today's entries, clipped to today; Mine = on this project.</summary>
        public List<(DateTime Start, DateTime End, bool Mine)> Segments = new List<(DateTime, DateTime, bool)>();
    }

    /// <summary>Dial shown in the middle of the screen when the Tiller is turned.</summary>
    public class DialWindow : Window
    {
        const double S = 380;          // drawing size: everything below is laid out on 380 x 380
        const double Size = 530;       // size on screen: the drawing is scaled up to it
        const double DotRadius = 160;  // radius of the ring

        // Colours of the dial, dark or light like the app (read at each drawing: the theme may change,
        // also by itself when it follows Windows). Fg = main text.
        static bool Light => Wpf.Ui.Appearance.ApplicationThemeManager.GetAppTheme() == Wpf.Ui.Appearance.ApplicationTheme.Light;
        static Brush Rgb(byte a, byte r, byte g, byte b)
        {
            var brush = new SolidColorBrush(Color.FromArgb(a, r, g, b));
            brush.Freeze();
            return brush;
        }
        static readonly Brush BgDark = Rgb(235, 28, 28, 34), BgLight = Rgb(242, 249, 249, 251);
        static readonly Brush DotIdleDark = Rgb(255, 110, 110, 125), DotIdleLight = Rgb(255, 172, 172, 184);
        static readonly Brush AccentDark = Rgb(255, 79, 195, 247), AccentLight = Rgb(255, 0, 95, 184);
        static readonly Brush GreenDark = Rgb(255, 46, 204, 113), GreenLight = Rgb(255, 16, 140, 60);
        static readonly Brush FgDark = Brushes.White, FgLight = Rgb(255, 27, 27, 30);
        static readonly Brush GreyDark = Rgb(255, 160, 160, 172), GreyLight = Rgb(255, 96, 96, 108);
        static readonly Brush TrackDark = Rgb(255, 58, 58, 68), TrackLight = Rgb(255, 222, 222, 230);
        static readonly Brush EdgeLight = Rgb(40, 0, 0, 0);
        static Brush Bg => Light ? BgLight : BgDark;
        static Brush DotIdle => Light ? DotIdleLight : DotIdleDark;
        static Brush Accent => Light ? AccentLight : AccentDark;
        static Brush Green => Light ? GreenLight : GreenDark;
        static Brush Fg => Light ? FgLight : FgDark;
        static Brush Grey => Light ? GreyLight : GreyDark;
        static Brush Track => Light ? TrackLight : TrackDark;

        readonly Canvas canvas;
        readonly DispatcherTimer hideTimer;
        IList<DialItem> items;
        int index;
        bool showingSelection;
        /// <summary>Shown at the top of the ring (name of the open folder), or null.</summary>
        string title;

        // Selection "slice": a wedge from the centre to the edge, in the colour of the selected item,
        // that turns to the selected item when the Tiller is turned
        readonly Path slice = new Path { IsHitTestVisible = false };
        readonly RotateTransform sliceRotate = new RotateTransform(0, S / 2, S / 2);
        int sliceCount = -1;

        /// <summary>Raised when the dial hides itself after a period without activity.</summary>
        public event Action AutoHidden;

        public DialWindow()
        {
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            Topmost = true;
            ShowInTaskbar = false;
            ShowActivated = false;
            ResizeMode = ResizeMode.NoResize;
            Width = Size;
            Height = Size;

            canvas = new Canvas { Width = S, Height = S, LayoutTransform = new ScaleTransform(Size / S, Size / S) };
            slice.RenderTransform = sliceRotate;
            Content = canvas;

            hideTimer = new DispatcherTimer();
            hideTimer.Tick += (s, e) =>
            {
                hideTimer.Stop();
                showingSelection = false;
                Hide();
                AutoHidden?.Invoke();
            };
        }

        void ShowFor(double seconds)
        {
            Left = (SystemParameters.PrimaryScreenWidth - Size) / 2;
            Top = (SystemParameters.PrimaryScreenHeight - Size) / 2;
            if (!IsVisible) Show();
            hideTimer.Stop();
            hideTimer.Interval = TimeSpan.FromSeconds(seconds);
            hideTimer.Start();
        }

        public void HideNow()
        {
            hideTimer.Stop();
            showingSelection = false;
            Hide();
        }

        // ------------------------------------------------------------ public views

        public void ShowSelection(IList<DialItem> list, int i, string runningId, TimeSpan? elapsed,
                                  double seconds = 3, string ringTitle = null)
        {
            items = list;
            index = i;
            title = ringTitle;
            showingSelection = true;
            DrawSelection(runningId, elapsed);
            ShowFor(seconds);
        }

        public void UpdateLive(string runningId, TimeSpan? elapsed)
        {
            if (showingSelection && IsVisible && items != null) DrawSelection(runningId, elapsed);
        }

        /// <summary>Value editor: big value in the middle, gauge on the ring.</summary>
        public void ShowValue(string title, string value, double fraction, string hint, double seconds = 10)
        {
            showingSelection = false;
            DrawBase();

            const int ticks = 30;
            int filled = (int)Math.Round(Math.Clamp(fraction, 0, 1) * ticks);
            for (int k = 0; k < ticks; k++)
            {
                double a = (-90 + 360.0 * k / ticks) * Math.PI / 180;
                bool on = k < filled;
                double d = on ? 10 : 6;
                var dot = new Ellipse { Width = d, Height = d, Fill = on ? Accent : DotIdle };
                Canvas.SetLeft(dot, S / 2 + DotRadius * Math.Cos(a) - d / 2);
                Canvas.SetTop(dot, S / 2 + DotRadius * Math.Sin(a) - d / 2);
                canvas.Children.Add(dot);
            }

            AddText(title, 15, Grey, S / 2 - 74, FontWeights.Normal);
            AddText(value, 44, Fg, S / 2 - 46, FontWeights.SemiBold);
            AddText(hint, 13, Accent, S / 2 + 26, FontWeights.Normal);
            ShowFor(seconds);
        }

        public void ShowMessage(string title, string subtitle)
        {
            showingSelection = false;
            DrawBase();
            AddText(title, 26, Fg, S / 2 - 40, FontWeights.SemiBold);
            AddText(subtitle, 16, Grey, S / 2 + 6, FontWeights.Normal);
            ShowFor(2.5);
        }

        /// <summary>
        /// Quick insights, like the original app: today and this week, time on the project
        /// against time on everything, a timeline of the day and a bar per day of the week.
        /// </summary>
        public void ShowInsights(DialInsights d, double seconds = 10)
        {
            showingSelection = false;
            DrawBase();
            var brush = d.Brush ?? Accent;
            const double W = 220, L = (S - W) / 2;

            AddText(d.Name, 22, Fg, 48, FontWeights.SemiBold);

            // Today
            AddHeader(Loc.T("Today").ToUpper(Loc.Culture), d.TodayMoney, 86);
            AddPair(d.TodayMine, d.TodayAll, brush, 100);

            // timeline of the day: 8:00-18:00, widened to the entries outside these hours
            int h0 = 8, h1 = 18;
            foreach (var sg in d.Segments)
            {
                h0 = Math.Min(h0, sg.Start.Hour);
                h1 = Math.Max(h1, (int)Math.Ceiling((sg.End - d.Day).TotalHours));
            }
            h1 = Math.Min(h1, 24);
            double from = h0 * 3600.0, span = (h1 - h0) * 3600.0;
            AddRect(L, 136, W, 4, Track);
            foreach (var sg in d.Segments.OrderBy(s => s.Mine)) // the project's segments on top
            {
                double x0 = L + W * ((sg.Start - d.Day).TotalSeconds - from) / span;
                double x1 = L + W * ((sg.End - d.Day).TotalSeconds - from) / span;
                AddRect(x0, sg.Mine ? 134 : 135, Math.Max(2, x1 - x0), sg.Mine ? 8 : 6, sg.Mine ? brush : DotIdle);
            }
            AddLabel($"{h0}:00", 10, Grey, L, 145, 60, TextAlignment.Left);
            AddLabel($"{(h0 + h1) / 2}:00", 10, Grey, S / 2 - 30, 145, 60, TextAlignment.Center);
            AddLabel($"{h1}:00", 10, Grey, L + W - 60, 145, 60, TextAlignment.Right);

            // This week: one bar per day, the project's share in its colour
            AddHeader(Loc.T("ThisWeek").ToUpper(Loc.Culture), d.WeekMoney, 166);
            AddPair(d.WeekMine, d.WeekAll, brush, 180);
            double max = Math.Max(1, d.DayAll.Max());
            const double baseY = 262, maxH = 44, bw = 14;
            double slot = W / 7;
            var dayNames = Loc.Culture.DateTimeFormat.AbbreviatedDayNames;
            for (int k = 0; k < 7; k++)
            {
                double cx = L + slot * (k + 0.5);
                double ha = Math.Max(2, d.DayAll[k] / max * maxH);
                AddRect(cx - bw / 2, baseY - ha, bw, ha, Track);
                if (d.DayMine[k] > 0)
                {
                    double hm = Math.Max(2, d.DayMine[k] / max * maxH);
                    AddRect(cx - bw / 2, baseY - hm, bw, hm, brush);
                }
                string name = dayNames[(k + 1) % 7].TrimEnd('.');
                if (name.Length > 2) name = name.Substring(0, 2);
                AddLabel(name, 10, k == d.TodayIndex ? Fg : Grey, cx - 15, 265, 30, TextAlignment.Center);
            }

            AddText(d.WeekAll > 0
                    ? Loc.F("InsightShareFmt", (int)Math.Round(100 * d.WeekMine / d.WeekAll))
                    : Loc.T("InsightNothingWeek"),
                13, Accent, 288, FontWeights.Normal);
            ShowFor(seconds);
        }

        // ------------------------------------------------------------ drawing

        void DrawBase()
        {
            canvas.Children.Clear();
            // light: a thin edge, so the disc stands out on a light desktop
            var bg = new Ellipse { Width = S, Height = S, Fill = Bg, Stroke = Light ? EdgeLight : null, StrokeThickness = 1 };
            canvas.Children.Add(bg);
        }

        void DrawSelection(string runningId, TimeSpan? elapsed)
        {
            DrawBase();
            int n = items.Count;
            if (n == 0) return;

            var selItem = items[index];
            UpdateSlice(n, selItem.Hollow ? Accent : selItem.Brush ?? Accent, animate: IsVisible);
            canvas.Children.Add(slice);

            for (int k = 0; k < n; k++)
            {
                double a = (-90 + 360.0 * k / n) * Math.PI / 180;
                var it = items[k];
                bool sel = k == index;
                bool run = it.Id == runningId;
                double d = sel ? 18 : (it.Folder ? 12 : 10);
                var dot = new Ellipse { Width = d, Height = d };
                if (it.Folder)
                {
                    // folder: ring in its colour, filled when selected; green ring if one of its projects runs
                    dot.Fill = sel ? (it.Brush ?? Accent) : Brushes.Transparent;
                    dot.Stroke = run ? Green : (sel ? Fg : (it.Brush ?? DotIdle));
                    dot.StrokeThickness = run ? 3 : (sel ? 2 : 3);
                }
                else
                {
                    dot.Fill = it.Hollow ? (sel ? Accent : Brushes.Transparent) : (it.Brush ?? (sel ? Accent : DotIdle));
                    // running project: green ring around its colour
                    dot.Stroke = run ? Green : (sel ? Fg : (it.Hollow ? DotIdle : null));
                    dot.StrokeThickness = run ? 3 : (sel || it.Hollow ? 2 : 0);
                }
                Canvas.SetLeft(dot, S / 2 + DotRadius * Math.Cos(a) - d / 2);
                Canvas.SetTop(dot, S / 2 + DotRadius * Math.Sin(a) - d / 2);
                canvas.Children.Add(dot);
            }

            var cur = items[index];
            if (!string.IsNullOrEmpty(title))
                AddText(title.ToUpper(Loc.Culture), 12, Grey, S / 2 - 106, FontWeights.SemiBold);
            if (n > 1)
            {
                AddText(items[(index - 1 + n) % n].Name, 13, Grey, S / 2 - 78, FontWeights.Normal);
                AddText(items[(index + 1) % n].Name, 13, Grey, S / 2 + 62, FontWeights.Normal);
            }
            AddText(cur.Name, 28, Fg, S / 2 - 46, FontWeights.SemiBold);

            if (cur.Id == runningId && elapsed.HasValue)
                AddText(Loc.F("DialRunningFmt", Fmt.Clock(elapsed.Value)), 15, Green, S / 2 + 2, FontWeights.Normal);
            else
                AddText(cur.Hint ?? Loc.T("TapToStart"), 15, Accent, S / 2 + 2, FontWeights.Normal);

            if (cur.Counted)
            {
                int total = 0, pos = 0;
                for (int k = 0; k < n; k++)
                {
                    if (!items[k].Counted) continue;
                    total++;
                    if (k == index) pos = total;
                }
                AddText($"{pos} / {total}", 12, Grey, S / 2 + 26, FontWeights.Normal);
            }
        }

        void UpdateSlice(int n, Brush brush, bool animate)
        {
            if (n != sliceCount)
            {
                sliceCount = n;
                slice.Data = MakeWedge(Math.Min(360.0 / n, 120)); // one item = a slice of 120° at most
            }

            // transparent around the text in the middle, coloured towards the edge
            var c = (brush as SolidColorBrush)?.Color ?? Colors.White;
            slice.Fill = new RadialGradientBrush
            {
                MappingMode = BrushMappingMode.Absolute,
                Center = new Point(S / 2, S / 2),
                GradientOrigin = new Point(S / 2, S / 2),
                RadiusX = S / 2,
                RadiusY = S / 2,
                GradientStops =
                {
                    new GradientStop(Color.FromArgb(0, c.R, c.G, c.B), 0.2),
                    new GradientStop(Color.FromArgb(150, c.R, c.G, c.B), 1),
                },
            };

            // turn the short way round to the selected item
            double target = 360.0 * index / n;
            double current = sliceRotate.Angle;
            double delta = ((target - current) % 360 + 540) % 360 - 180;
            if (Math.Abs(delta) < 0.01) return;
            if (!animate)
            {
                sliceRotate.BeginAnimation(RotateTransform.AngleProperty, null);
                sliceRotate.Angle = target;
                return;
            }
            sliceRotate.BeginAnimation(RotateTransform.AngleProperty,
                new DoubleAnimation(current + delta, TimeSpan.FromMilliseconds(180))
                {
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
                });
        }

        /// <summary>Wedge from the centre to the edge, pointing up (12 o'clock).</summary>
        static Geometry MakeWedge(double sweepDeg)
        {
            double c = S / 2, r = S / 2;
            double a0 = (-90 - sweepDeg / 2) * Math.PI / 180, a1 = (-90 + sweepDeg / 2) * Math.PI / 180;
            var fig = new PathFigure { StartPoint = new Point(c, c), IsClosed = true, IsFilled = true };
            fig.Segments.Add(new LineSegment(new Point(c + r * Math.Cos(a0), c + r * Math.Sin(a0)), false));
            fig.Segments.Add(new ArcSegment(new Point(c + r * Math.Cos(a1), c + r * Math.Sin(a1)),
                new Size(r, r), 0, sweepDeg > 180, SweepDirection.Clockwise, false));
            var g = new PathGeometry();
            g.Figures.Add(fig);
            g.Freeze();
            return g;
        }

        /// <summary>"2 h 05  /  5 h 10": time on the project in its colour, total in grey.</summary>
        void AddPair(double mine, double all, Brush brush, double top)
        {
            const double w = 250;
            var tb = new TextBlock
            {
                FontFamily = new FontFamily("Segoe UI"),
                TextAlignment = TextAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Width = w
            };
            tb.Inlines.Add(new Run(Fmt.Short(TimeSpan.FromSeconds(mine)))
                { Foreground = brush, FontSize = 22, FontWeight = FontWeights.SemiBold });
            tb.Inlines.Add(new Run("  /  " + Fmt.Short(TimeSpan.FromSeconds(all)))
                { Foreground = Grey, FontSize = 15 });
            Canvas.SetLeft(tb, (S - w) / 2);
            Canvas.SetTop(tb, top);
            canvas.Children.Add(tb);
        }

        void AddRect(double left, double top, double width, double height, Brush brush)
        {
            var r = new Rectangle { Width = width, Height = height, Fill = brush, RadiusX = 2, RadiusY = 2 };
            Canvas.SetLeft(r, left);
            Canvas.SetTop(r, top);
            canvas.Children.Add(r);
        }

        void AddLabel(string text, double size, Brush brush, double left, double top, double width, TextAlignment align)
        {
            var tb = new TextBlock
            {
                Text = text,
                FontSize = size,
                FontFamily = new FontFamily("Segoe UI"),
                Foreground = brush,
                TextAlignment = align,
                Width = width
            };
            Canvas.SetLeft(tb, left);
            Canvas.SetTop(tb, top);
            canvas.Children.Add(tb);
        }

        /// <summary>Section title ("TODAY"), followed by the amount of the project (hourly rate) when there is one.</summary>
        void AddHeader(string title, string amount, double top)
        {
            const double w = 250;
            var tb = new TextBlock
            {
                FontFamily = new FontFamily("Segoe UI"),
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                TextAlignment = TextAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Width = w
            };
            tb.Inlines.Add(new Run(title) { Foreground = Grey });
            if (amount != null)
            {
                tb.Inlines.Add(new Run("  ·  ") { Foreground = Grey });
                tb.Inlines.Add(new Run(amount) { Foreground = Fg });
            }
            Canvas.SetLeft(tb, (S - w) / 2);
            Canvas.SetTop(tb, top);
            canvas.Children.Add(tb);
        }

        void AddText(string text, double size, Brush brush, double top, FontWeight weight, double w = 250)
        {
            var tb = new TextBlock
            {
                Text = text,
                FontSize = size,
                FontFamily = new FontFamily("Segoe UI"),
                Foreground = brush,
                FontWeight = weight,
                TextAlignment = TextAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Width = w
            };
            Canvas.SetLeft(tb, (S - w) / 2);
            Canvas.SetTop(tb, top);
            canvas.Children.Add(tb);
        }
    }
}
