using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace TillerApp
{
    /// <summary>
    /// Small always-on-top card shown while the main window is minimised or closed to the notification area
    /// (setting "widget"): running project, time, amount. Dragged anywhere; its position is kept.
    /// Double-click opens the app; right-click: open, stop the timer, hide the widget.
    /// </summary>
    public class WidgetWindow : Window
    {
        static bool Light => Wpf.Ui.Appearance.ApplicationThemeManager.GetAppTheme() == Wpf.Ui.Appearance.ApplicationTheme.Light;
        static Brush Rgb(byte a, byte r, byte g, byte b)
        {
            var brush = new SolidColorBrush(Color.FromArgb(a, r, g, b));
            brush.Freeze();
            return brush;
        }
        static readonly Brush BgDark = Rgb(235, 32, 32, 38), BgLight = Rgb(242, 250, 250, 252);
        static readonly Brush EdgeDark = Rgb(40, 255, 255, 255), EdgeLight = Rgb(36, 0, 0, 0);
        static readonly Brush FgDark = Brushes.White, FgLight = Rgb(255, 27, 27, 30);
        static readonly Brush GreyDark = Rgb(255, 165, 165, 177), GreyLight = Rgb(255, 96, 96, 108);
        static readonly Brush IdleDot = Rgb(255, 120, 120, 132);

        readonly Border card;
        readonly Ellipse dot;
        readonly TextBlock nameText, clockText, amountText;
        readonly MenuItem stopItem;

        /// <summary>Double-click or "Open".</summary>
        public event Action OpenRequested;
        public event Action StopRequested;
        /// <summary>"Hide the widget": turns the setting off.</summary>
        public event Action HideRequested;
        /// <summary>After a drag: the new position (left, top), to save.</summary>
        public event Action<double, double> Moved;

        public WidgetWindow()
        {
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            Topmost = true;
            ShowInTaskbar = false;
            ShowActivated = false;
            ResizeMode = ResizeMode.NoResize;
            SizeToContent = SizeToContent.WidthAndHeight;
            Title = "Tiller Reborn";

            dot = new Ellipse { Width = 12, Height = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
            nameText = new TextBlock { FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 200 };
            // tabular figures: the clock and the amount do not jump as the seconds change
            clockText = new TextBlock
            {
                FontSize = 22, FontWeight = FontWeights.SemiBold,
                FontFamily = new FontFamily("Segoe UI Variable Display, Segoe UI"),
            };
            amountText = new TextBlock
            {
                FontSize = 14, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(14, 0, 0, 4), Visibility = Visibility.Collapsed,
            };
            var texts = new StackPanel();
            texts.Children.Add(nameText);
            texts.Children.Add(clockText);
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(dot);
            row.Children.Add(texts);
            row.Children.Add(amountText);

            card = new Border
            {
                CornerRadius = new CornerRadius(14),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(16, 10, 18, 10),
                MinWidth = 170,
                Child = row,
                Cursor = Cursors.SizeAll,
                ToolTip = Loc.T("WidgetTip"),
                Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 16, ShadowDepth = 2, Opacity = 0.3 },
            };
            // room for the shadow
            Content = new Border { Padding = new Thickness(10), Child = card };
            Typography.SetNumeralAlignment(clockText, FontNumeralAlignment.Tabular);
            Typography.SetNumeralAlignment(amountText, FontNumeralAlignment.Tabular);

            var menu = new ContextMenu();
            var open = new MenuItem { Header = Loc.T("TrayOpen") };
            open.Click += (s, e) => OpenRequested?.Invoke();
            stopItem = new MenuItem { Header = Loc.T("TrayStop") };
            stopItem.Click += (s, e) => StopRequested?.Invoke();
            var hide = new MenuItem { Header = Loc.T("WidgetHide") };
            hide.Click += (s, e) => HideRequested?.Invoke();
            menu.Items.Add(open);
            menu.Items.Add(stopItem);
            menu.Items.Add(new Separator());
            menu.Items.Add(hide);
            card.ContextMenu = menu;
            menu.Opened += (s, e) =>
            {
                // texts follow the language
                open.Header = Loc.T("TrayOpen");
                stopItem.Header = Loc.T("TrayStop");
                hide.Header = Loc.T("WidgetHide");
            };

            card.MouseLeftButtonDown += (s, e) =>
            {
                if (e.ClickCount == 2)
                {
                    OpenRequested?.Invoke();
                    return;
                }
                try { DragMove(); } catch (InvalidOperationException) { return; } // button already released
                Moved?.Invoke(Left, Top);
            };
        }

        /// <summary>Puts the widget at the saved position, or at the bottom right of the main screen the first
        /// time. Kept on the screens (a monitor may have been unplugged since).</summary>
        public void Place(double? left, double? top)
        {
            UpdateLayout();
            double w = ActualWidth > 0 ? ActualWidth : 260, h = ActualHeight > 0 ? ActualHeight : 80;
            var work = SystemParameters.WorkArea;
            double x = left ?? work.Right - w - 12, y = top ?? work.Bottom - h - 12;
            double vl = SystemParameters.VirtualScreenLeft, vt = SystemParameters.VirtualScreenTop;
            double vr = vl + SystemParameters.VirtualScreenWidth, vb = vt + SystemParameters.VirtualScreenHeight;
            Left = Math.Max(vl, Math.Min(x, vr - w));
            Top = Math.Max(vt, Math.Min(y, vb - h));
        }

        /// <summary>Running project (null = no timer), its colour, time and amount (null = none or hidden).</summary>
        public void Update(string name, Brush color, TimeSpan? elapsed, string amount, bool amountIsCost)
        {
            card.ToolTip = Loc.T("WidgetTip"); // follows the language
            bool light = Light;
            card.Background = light ? BgLight : BgDark;
            card.BorderBrush = light ? EdgeLight : EdgeDark;
            var fg = light ? FgLight : FgDark;
            var grey = light ? GreyLight : GreyDark;

            bool running = elapsed != null;
            dot.Fill = running ? color ?? IdleDot : IdleDot;
            nameText.Text = running ? name : Loc.T("NoTimer");
            nameText.Foreground = grey;
            clockText.Text = Fmt.Clock(elapsed ?? TimeSpan.Zero);
            clockText.Foreground = fg;
            clockText.Opacity = running ? 1 : 0.4;
            amountText.Text = amount ?? "";
            amountText.Visibility = amount == null ? Visibility.Collapsed : Visibility.Visible;
            if (amountIsCost) amountText.SetResourceReference(TextBlock.ForegroundProperty, "SystemFillColorCriticalBrush");
            else amountText.Foreground = fg;
            stopItem.IsEnabled = running;
        }
    }
}
