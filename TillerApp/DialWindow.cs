using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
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

    /// <summary>Dial shown in the middle of the screen when the Tiller is turned.</summary>
    public class DialWindow : Window
    {
        const double S = 380;          // window size
        const double DotRadius = 160;  // radius of the ring

        static readonly Brush Bg = new SolidColorBrush(Color.FromArgb(235, 28, 28, 34));
        static readonly Brush DotIdle = new SolidColorBrush(Color.FromArgb(255, 110, 110, 125));
        static readonly Brush Accent = new SolidColorBrush(Color.FromArgb(255, 79, 195, 247));
        static readonly Brush Green = new SolidColorBrush(Color.FromArgb(255, 46, 204, 113));
        static readonly Brush White = Brushes.White;
        static readonly Brush Grey = new SolidColorBrush(Color.FromArgb(255, 160, 160, 172));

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
            Width = S;
            Height = S;

            canvas = new Canvas { Width = S, Height = S };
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
            Left = (SystemParameters.PrimaryScreenWidth - S) / 2;
            Top = (SystemParameters.PrimaryScreenHeight - S) / 2;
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
            AddText(value, 44, White, S / 2 - 46, FontWeights.SemiBold);
            AddText(hint, 13, Accent, S / 2 + 26, FontWeights.Normal);
            ShowFor(seconds);
        }

        public void ShowMessage(string title, string subtitle)
        {
            showingSelection = false;
            DrawBase();
            AddText(title, 26, White, S / 2 - 40, FontWeights.SemiBold);
            AddText(subtitle, 16, Grey, S / 2 + 6, FontWeights.Normal);
            ShowFor(2.5);
        }

        // ------------------------------------------------------------ drawing

        void DrawBase()
        {
            canvas.Children.Clear();
            var bg = new Ellipse { Width = S, Height = S, Fill = Bg };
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
                    dot.Stroke = run ? Green : (sel ? White : (it.Brush ?? DotIdle));
                    dot.StrokeThickness = run ? 3 : (sel ? 2 : 3);
                }
                else
                {
                    dot.Fill = it.Hollow ? (sel ? Accent : Brushes.Transparent) : (it.Brush ?? (sel ? Accent : DotIdle));
                    // running project: green ring around its colour
                    dot.Stroke = run ? Green : (sel ? White : (it.Hollow ? DotIdle : null));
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
            AddText(cur.Name, 28, White, S / 2 - 46, FontWeights.SemiBold);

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

        void AddText(string text, double size, Brush brush, double top, FontWeight weight)
        {
            const double w = 250;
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
