using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Microsoft.Win32;

namespace TillerApp
{
    // Away detection: while a timer runs, no keyboard nor mouse for Settings.IdleMinutes (or a locked / sleeping PC)
    // = away since the last input. Back at the PC, the app asks what to do with that time: keep it, take it out and
    // carry on, or take it out and stop. Only this PC is watched; the setting is shared with the account (the
    // website shows it too). If the timer was stopped or changed meanwhile (here, another PC, the website), nothing
    // is asked.
    public partial class App
    {
        [StructLayout(LayoutKind.Sequential)]
        struct LastInputInfo
        {
            public uint cbSize;
            public uint dwTime;
        }

        [DllImport("user32.dll")]
        static extern bool GetLastInputInfo(ref LastInputInfo info);

        /// <summary>Time since the last keyboard or mouse input on this PC.</summary>
        static TimeSpan SinceLastInput()
        {
            var info = new LastInputInfo { cbSize = (uint)Marshal.SizeOf<LastInputInfo>() };
            if (!GetLastInputInfo(ref info)) return TimeSpan.Zero;
            uint ms = unchecked((uint)Environment.TickCount - info.dwTime);
            return TimeSpan.FromMilliseconds(ms);
        }

        DispatcherTimer awayTimer;
        DateTime? awaySince;      // local time of the last input before the absence; null = not away
        string awayEntryId;       // the running entry when the absence began
        bool sessionAway;         // PC locked or asleep: back only once unlocked / woken up
        AwayWindow awayWindow;    // the question, while it is open

        void StartAwayWatch()
        {
            awayTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
            awayTimer.Tick += (s, a) => AwayTick();
            awayTimer.Start();
            SystemEvents.SessionSwitch += OnSessionSwitch;
            SystemEvents.PowerModeChanged += OnPowerModeChanged;
        }

        void StopAwayWatch()
        {
            // static events: detach, or the app is kept alive by them
            SystemEvents.SessionSwitch -= OnSessionSwitch;
            SystemEvents.PowerModeChanged -= OnPowerModeChanged;
            awayTimer?.Stop();
        }

        TimeSpan AwayLimit => TimeSpan.FromMinutes(Store.Data.Settings.IdleMinutes);

        void OnSessionSwitch(object sender, SessionSwitchEventArgs e)
        {
            if (e.Reason == SessionSwitchReason.SessionLock) Dispatcher.BeginInvoke(new Action(() => LeftPc()));
            else if (e.Reason == SessionSwitchReason.SessionUnlock) Dispatcher.BeginInvoke(new Action(() => BackAtPc()));
        }

        void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e)
        {
            if (e.Mode == PowerModes.Suspend) Dispatcher.BeginInvoke(new Action(() => LeftPc()));
            else if (e.Mode == PowerModes.Resume) Dispatcher.BeginInvoke(new Action(() => BackAtPc()));
        }

        /// <summary>Locked or going to sleep: away from now on (or from the last input, if that is older).</summary>
        void LeftPc()
        {
            sessionAway = true;
            var r = Store?.Running;
            if (awaySince != null || awayWindow != null || r == null || Store.Data.Settings.IdleMinutes <= 0) return;
            awaySince = DateTime.Now - SinceLastInput();
            awayEntryId = r.Id;
        }

        /// <summary>Unlocked or woken up: the next tick sees the input and asks (if the absence was long enough).</summary>
        void BackAtPc()
        {
            sessionAway = false;
            AwayTick();
        }

        void AwayTick()
        {
            if (Store == null || awayWindow != null) return;
            var r = Store.Running;
            if (Store.Data.Settings.IdleMinutes <= 0 || r == null)
            {
                awaySince = null;
                return;
            }
            if (sessionAway) return;
            var idle = SinceLastInput();
            if (awaySince == null)
            {
                if (idle >= AwayLimit)
                {
                    awaySince = DateTime.Now - idle;
                    awayEntryId = r.Id;
                }
                return;
            }
            if (idle < TimeSpan.FromSeconds(15)) AskAboutAway(DateTime.Now - idle);
        }

        /// <summary>Back at the PC since <paramref name="back"/>: asks, if the same timer still runs and the absence lasted.</summary>
        void AskAboutAway(DateTime back)
        {
            var since = awaySince.Value;
            var entryId = awayEntryId;
            awaySince = null;
            var r = Store.Running;
            if (r == null || r.Id != entryId || !Store.CanTrackIn(r.TeamId)) return;
            if (since < r.Start) since = r.Start;
            if (back - since < AwayLimit) return; // a short break (a quick lock): not worth a question

            var p = Store.ProjectOf(r);
            awayWindow = new AwayWindow(Store.FullName(p) ?? Loc.T("Timer"), since, back);
            awayWindow.Closed += (s, a) =>
            {
                var choice = awayWindow.Choice;
                awayWindow = null;
                if (choice == AwayChoice.Keep) return;
                if (!Store.RemoveAway(entryId, since, choice == AwayChoice.RemoveAndContinue ? back : (DateTime?)null)) return;
                device.SetLed(Store.Running != null);
                DialMessage(Store.FullName(p) ?? Loc.T("Timer"), Loc.F("AwayRemovedFmt", Fmt.Long(back - since)));
                RefreshAll();
            };
            awayWindow.Show();
            awayWindow.Activate();
        }
    }

    public enum AwayChoice { Keep, RemoveAndContinue, RemoveAndStop }

    /// <summary>The question asked back at the PC. Closing it without a choice keeps the time.</summary>
    public class AwayWindow : Window
    {
        public AwayChoice Choice { get; private set; } = AwayChoice.Keep;

        public AwayWindow(string project, DateTime since, DateTime back)
        {
            Title = "Tiller Reborn";
            SizeToContent = SizeToContent.WidthAndHeight;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Topmost = true;
            SetResourceReference(BackgroundProperty, "ApplicationBackgroundBrush");
            SetResourceReference(ForegroundProperty, "TextFillColorPrimaryBrush");

            var panel = new StackPanel { Margin = new Thickness(24, 20, 24, 20), MaxWidth = 460 };
            panel.Children.Add(new TextBlock
            {
                Text = Loc.T("AwayTitle"), FontSize = 18, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 8),
            });
            string span = since.Date == back.Date
                ? since.ToString("HH:mm") + " – " + back.ToString("HH:mm")
                : since.ToString("ddd HH:mm", Loc.Culture) + " – " + back.ToString("ddd HH:mm", Loc.Culture);
            panel.Children.Add(new TextBlock
            {
                Text = Loc.F("AwayTextFmt", project, span, Fmt.Long(back - since)),
                TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 18),
            });

            var buttons = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right };
            buttons.Children.Add(Make(Loc.T("AwayKeep"), AwayChoice.Keep, false));
            buttons.Children.Add(Make(Loc.T("AwayRemoveStop"), AwayChoice.RemoveAndStop, false));
            buttons.Children.Add(Make(Loc.T("AwayRemoveContinue"), AwayChoice.RemoveAndContinue, true));
            panel.Children.Add(buttons);
            Content = panel;
        }

        Wpf.Ui.Controls.Button Make(string text, AwayChoice choice, bool primary)
        {
            var b = new Wpf.Ui.Controls.Button { Content = text, Margin = new Thickness(8, 0, 0, 0) };
            if (primary) b.Appearance = Wpf.Ui.Controls.ControlAppearance.Primary;
            b.Click += (s, a) => { Choice = choice; Close(); };
            return b;
        }
    }
}
