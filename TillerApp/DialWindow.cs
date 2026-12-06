using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace TillerApp
{
    /// <summary>Dial shown in the middle of the screen when the Tiller is turned.</summary>
    public class DialWindow : Window
    {
        const double S = 380;          // window size
        const double DotRadius = 160;  // radius of the project ring

        static readonly Brush Bg = new SolidColorBrush(Color.FromArgb(235, 28, 28, 34));
        static readonly Brush Ring = new SolidColorBrush(Color.FromArgb(255, 60, 60, 70));
        static readonly Brush DotIdle = new SolidColorBrush(Color.FromArgb(255, 110, 110, 125));
        static readonly Brush Accent = new SolidColorBrush(Color.FromArgb(255, 79, 195, 247));
        static readonly Brush Green = new SolidColorBrush(Color.FromArgb(255, 46, 204, 113));
        static readonly Brush White = Brushes.White;
        static readonly Brush Grey = new SolidColorBrush(Color.FromArgb(255, 160, 160, 172));

        readonly Canvas canvas;
        readonly DispatcherTimer hideTimer;
        IList<Project> projects;
        int index;

        public bool IsSelecting { get; private set; }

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
            Content = canvas;

            hideTimer = new DispatcherTimer();
            hideTimer.Tick += (s, e) =>
            {
                hideTimer.Stop();
                IsSelecting = false;
                Hide();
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

        public void ShowSelection(IList<Project> list, int i, string runningId, TimeSpan? elapsed)
        {
            projects = list;
            index = i;
            IsSelecting = true;
            DrawSelection(runningId, elapsed);
            ShowFor(3);
        }

        public void UpdateLive(string runningId, TimeSpan? elapsed)
        {
            if (IsSelecting && IsVisible && projects != null) DrawSelection(runningId, elapsed);
        }

        public void ShowMessage(string title, string subtitle)
        {
            IsSelecting = false;
            DrawBase();
            AddText(title, 26, White, S / 2 - 40, FontWeights.SemiBold);
            AddText(subtitle, 16, Grey, S / 2 + 6, FontWeights.Normal);
            ShowFor(2.5);
        }

        void DrawBase()
        {
            canvas.Children.Clear();
            var bg = new Ellipse { Width = S - 4, Height = S - 4, Fill = Bg, Stroke = Ring, StrokeThickness = 2 };
            Canvas.SetLeft(bg, 2);
            Canvas.SetTop(bg, 2);
            canvas.Children.Add(bg);
        }

        void DrawSelection(string runningId, TimeSpan? elapsed)
        {
            DrawBase();
            int n = projects.Count;
            if (n == 0) return;

            for (int k = 0; k < n; k++)
            {
                double a = (-90 + 360.0 * k / n) * Math.PI / 180;
                bool sel = k == index;
                bool run = projects[k].Id == runningId;
                double d = sel ? 18 : 10;
                var dot = new Ellipse
                {
                    Width = d,
                    Height = d,
                    Fill = run ? Green : (sel ? Accent : DotIdle),
                    Stroke = sel ? White : null,
                    StrokeThickness = sel ? 2 : 0
                };
                Canvas.SetLeft(dot, S / 2 + DotRadius * Math.Cos(a) - d / 2);
                Canvas.SetTop(dot, S / 2 + DotRadius * Math.Sin(a) - d / 2);
                canvas.Children.Add(dot);
            }

            var cur = projects[index];
            if (n > 1)
            {
                AddText(projects[(index - 1 + n) % n].Name, 13, Grey, S / 2 - 78, FontWeights.Normal);
                AddText(projects[(index + 1) % n].Name, 13, Grey, S / 2 + 62, FontWeights.Normal);
            }
            AddText(cur.Name, 28, White, S / 2 - 46, FontWeights.SemiBold);

            if (cur.Id == runningId && elapsed.HasValue)
                AddText(Loc.F("DialRunningFmt", Fmt.Clock(elapsed.Value)), 15, Green, S / 2 + 2, FontWeights.Normal);
            else
                AddText(Loc.T("TapToStart"), 15, Accent, S / 2 + 2, FontWeights.Normal);

            AddText($"{index + 1} / {n}", 12, Grey, S / 2 + 26, FontWeights.Normal);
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
