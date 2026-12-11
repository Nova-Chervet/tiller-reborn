using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Microsoft.Win32;
using UiControls = Wpf.Ui.Controls;

namespace TillerApp
{
    public class ProjectRow
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public string TotalText { get; set; }
        public Brush Brush { get; set; }
        /// <summary>Projects inside a folder are indented.</summary>
        public Thickness Indent { get; set; }
        public Visibility FolderVisibility { get; set; }
        public FontWeight Weight { get; set; }
    }

    /// <summary>A row with a duration and an amount that grow while its entry runs (updated every second).</summary>
    public class LiveRow : INotifyPropertyChanged
    {
        string durationText, amountText;
        public event PropertyChangedEventHandler PropertyChanged;

        public string DurationText
        {
            get => durationText;
            set { if (durationText == value) return; durationText = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(DurationText))); }
        }

        /// <summary>Theoretical amount (hourly rate), null = none or hidden.</summary>
        public string AmountText
        {
            get => amountText;
            set { if (amountText == value) return; amountText = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(AmountText))); }
        }
    }

    public class EntryRow : LiveRow
    {
        public string Id { get; set; }
        public string Date { get; set; }
        public string RangeText { get; set; }
        public Visibility DeleteVisibility { get; set; }
        /// <summary>Project of the entry, shown when a folder is selected.</summary>
        public string ProjectName { get; set; }
        public Brush ProjectBrush { get; set; }
        public Visibility ProjectVisibility { get; set; }
        /// <summary>Comment of the entry (edited in the entry dialog).</summary>
        public string Note { get; set; }
        public bool AmountIsCost { get; set; }
    }

    public class ChipRow
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public Brush Brush { get; set; }
        public UiControls.ControlAppearance Appearance { get; set; }
        /// <summary>Team project (null = personal).</summary>
        public int? TeamId { get; set; }
        public bool Enabled { get; set; } = true;
    }

    /// <summary>The projects of one team on the timer page.</summary>
    public class TeamChips
    {
        public string Title { get; set; }
        public string Subtitle { get; set; }
        public Visibility SubtitleVisibility { get; set; }
        public List<ChipRow> Chips { get; set; }
    }

    public class TodayRow : LiveRow
    {
        public string Id { get; set; }
        public string Note { get; set; }
        public string Name { get; set; }
        public Brush Brush { get; set; }
        public string RangeText { get; set; }
        public bool AmountIsCost { get; set; }
    }

    /// <summary>"Start with Windows" through the per-user Run registry key.</summary>
    static class StartupHelper
    {
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        const string ValueName = "TillerReborn";

        public static bool IsEnabled()
        {
            using (var k = Registry.CurrentUser.OpenSubKey(RunKey))
                return k?.GetValue(ValueName) != null;
        }

        public static void Set(bool on)
        {
            using (var k = Registry.CurrentUser.CreateSubKey(RunKey))
            {
                if (on) k.SetValue(ValueName, $"\"{Updater.ExePath}\" --minimized");
                else k.DeleteValue(ValueName, false);
            }
        }
    }

    public partial class MainWindow : UiControls.FluentWindow
    {
        static readonly Brush GreenBrush = new SolidColorBrush(Color.FromRgb(46, 204, 113));
        static readonly Brush GreyBrush = new SolidColorBrush(Color.FromRgb(130, 130, 140));

        readonly App app;
        bool refreshing;
        bool connected;
        string page = "home";
        int periodDays = 7;
        TaskCompletionSource<string> dialogTcs;
        string dialogColor;
        string dialogParent;
        /// <summary>Hourly rate chosen in the project dialog: kind null = no rate; currency null = the account's.</summary>
        string dialogRateKind;
        /// <summary>The rate in the dialog is a folder's (no "inherit", no "none" of its own).</summary>
        bool dialogRateIsFolder;
        decimal? dialogRate;
        string dialogCurrency;
        /// <summary>Statistics grouped by folder instead of by project.</summary>
        bool statsByFolder;
        /// <summary>Statistics in amounts (hourly rates) instead of time, in statsCurrency (null = the account's).</summary>
        bool statsMoney;
        string statsCurrency;
        /// <summary>Project to select in the list at the next refresh (e.g. just created).</summary>
        string pendingSelect;

        public MainWindow(App app)
        {
            InitializeComponent();
            this.app = app;

            var v = typeof(App).Assembly.GetName().Version;
            VersionText.Text = Loc.F("VersionFmt", v == null ? "?" : v.ToString(3));
            SyncEmailBox.Text = app.Store.Data.Sync.Email ?? "";
            SyncServerBox.Text = app.Store.Data.Sync.ServerUrl ?? "";

            refreshing = true;
            NavList.SelectedIndex = 0;
            refreshing = false;
            SetConnected(false);
            RefreshSettings();
            UpdatePeriodButtons();
            UpdateGroupButtons();

            // Minimise = go to the notification area
            StateChanged += (s, e) =>
            {
                if (WindowState == WindowState.Minimized) Hide();
            };
        }

        protected override void OnClosing(CancelEventArgs e)
        {
            // The close button only hides the window; quit from the tray icon (right-click > Quit)
            if (!app.Quitting)
            {
                e.Cancel = true;
                Hide();
            }
            base.OnClosing(e);
        }

        string SelectedProjectId => (ProjectsList.SelectedItem as ProjectRow)?.Id;

        // ============================================================ navigation

        void Nav_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!(NavList.SelectedItem is ListBoxItem item)) return;
            page = (string)item.Tag;
            HomePage.Visibility = page == "home" ? Visibility.Visible : Visibility.Collapsed;
            ProjectsPage.Visibility = page == "projects" ? Visibility.Visible : Visibility.Collapsed;
            CalendarPage.Visibility = page == "calendar" ? Visibility.Visible : Visibility.Collapsed;
            StatsPage.Visibility = page == "stats" ? Visibility.Visible : Visibility.Collapsed;
            SettingsPage.Visibility = page == "settings" ? Visibility.Visible : Visibility.Collapsed;
            if (page == "calendar") RefreshCalendar();
            if (page == "stats") RefreshStats();
            if (page == "settings") { RefreshSettings(); app.RefreshAccount(); }
        }

        // ============================================================ refresh

        /// <summary>Timeular cube: null = switched off, else connected or not.</summary>
        bool? cubeConnected;

        public void SetConnected(bool isConnected)
        {
            connected = isConnected;
            UpdateStatus();
        }

        public void SetCubeConnected(bool? isConnected)
        {
            cubeConnected = isConnected;
            UpdateStatus();
            RefreshCubeStatus();
        }

        /// <summary>Bottom of the sidebar: the Tiller, and the cube when it is switched on. With the cube on, a missing
        /// Tiller is not mentioned (the cube may be all there is on this PC).</summary>
        void UpdateStatus()
        {
            var parts = new List<string>();
            if (cubeConnected == null) parts.Add(Loc.T(connected ? "Connected" : "Disconnected"));
            else
            {
                if (connected) parts.Add(Loc.T("Connected"));
                parts.Add(Loc.T(cubeConnected == true ? "CubeConnected" : "CubeSearching"));
            }
            StatusDot.Fill = connected || cubeConnected == true ? GreenBrush : GreyBrush;
            StatusText.Text = string.Join("\n", parts);
        }

        public void OnLanguageChanged()
        {
            SetConnected(connected);
            var v = typeof(App).Assembly.GetName().Version;
            VersionText.Text = Loc.F("VersionFmt", v == null ? "?" : v.ToString(3));
            RefreshSettings();
            if (page == "calendar") RefreshCalendar(); // day and month names
        }

        /// <summary>Called by the app after any data change.</summary>
        public void RefreshData()
        {
            RefreshProjects();
            RefreshHome();
            RefreshSettings();
            if (page == "calendar") RefreshCalendar();
            if (page == "stats") RefreshStats();
        }

        void RefreshProjects()
        {
            refreshing = true;
            var selected = pendingSelect ?? SelectedProjectId ?? app.Store.Data.LastProjectId;
            pendingSelect = null;
            var rows = app.Store.Ordered().Select(p => new ProjectRow
            {
                Id = p.Id,
                Name = p.Name,
                TotalText = Fmt.Short(app.Store.TotalFor(p.Id)),
                Brush = Ui.BrushOf(p.Color),
                Indent = new Thickness(p.ParentId != null ? 20 : 2, 6, 2, 6),
                FolderVisibility = p.IsFolder ? Visibility.Visible : Visibility.Collapsed,
                Weight = p.IsFolder ? FontWeights.SemiBold : FontWeights.Normal
            }).ToList();
            ProjectsList.ItemsSource = rows;
            ProjectsList.SelectedItem = rows.FirstOrDefault(r => r.Id == selected);
            NoProjectsText.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            refreshing = false;
            RefreshEntries();
        }

        void RefreshEntries()
        {
            var p = app.Store.Find(SelectedProjectId);
            if (p == null)
            {
                ProjectPanel.Visibility = Visibility.Collapsed;
                EmptyHint.Visibility = Visibility.Visible;
                return;
            }
            ProjectPanel.Visibility = Visibility.Visible;
            EmptyHint.Visibility = Visibility.Collapsed;

            bool folder = p.IsFolder;
            MoveUpButton.IsEnabled = app.Store.CanMove(p.Id, -1);
            MoveDownButton.IsEnabled = app.Store.CanMove(p.Id, +1);
            var entries = app.Store.EntriesFor(p.Id);
            ProjectTitle.Text = p.Name;
            ProjectColorDot.Fill = Ui.BrushOf(p.Color);
            if (folder)
            {
                int children = app.Store.ChildrenOf(p.Id).Count;
                ProjectTotal.Text = entries.Count == 0
                    ? Loc.F("FolderCountFmt", children)
                    : Loc.F("FolderTotalFmt", Fmt.Long(app.Store.TotalFor(p.Id)), children, entries.Count);
            }
            else
                ProjectTotal.Text = entries.Count == 0
                    ? Loc.T("NoEntriesShort")
                    : Loc.F("TotalFmt", Fmt.Long(app.Store.TotalFor(p.Id)), entries.Count);
            bool amounts = app.Store.ShowAmounts;
            var value = amounts && entries.Count > 0 ? Money.Format(app.Store.ValueFor(p.Id), true) : "";
            if (value.Length > 0) ProjectTotal.Text += " · " + value;
            var rate = amounts ? app.Store.ProjectRate(p) : null;
            ProjectRateText.Text = rate == null ? "" : Money.RateText(rate) + " · " + Loc.T(rate.IsCost ? "RateCost" : "RateIncome")
                + (rate.From != null ? " · " + Loc.F("RateInheritedFmt", app.Store.Find(rate.From)?.Name ?? "?")
                   : p.IsFolder ? " · " + Loc.T("RateFolderShort") : "");
            ProjectRateText.Visibility = rate == null ? Visibility.Collapsed : Visibility.Visible;
            NoEntriesText.Text = Loc.T(folder ? "NoEntriesFolder" : "NoEntries");
            NoEntriesText.Visibility = entries.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            EntriesList.ItemsSource = entries.Select(e => new EntryRow
            {
                AmountText = AmountOf(e, (e.End ?? DateTime.Now) - e.Start),
                AmountIsCost = app.Store.EntryRate(e)?.IsCost == true,
                ProjectName = folder ? app.Store.Find(e.ProjectId)?.Name : null,
                ProjectBrush = folder ? Ui.BrushOf(app.Store.Find(e.ProjectId)?.Color) : null,
                ProjectVisibility = folder ? Visibility.Visible : Visibility.Collapsed,
                Id = e.Id,
                Date = e.Start.ToString("ddd dd MMM yyyy", Loc.Culture),
                RangeText = e.Start.ToString("HH:mm:ss") + "  →  " + (e.End.HasValue ? e.End.Value.ToString("HH:mm:ss") : Loc.T("RunningShort")),
                DurationText = Fmt.Long((e.End ?? DateTime.Now) - e.Start),
                Note = e.Note,
                DeleteVisibility = e.End.HasValue ? Visibility.Visible : Visibility.Hidden
            }).ToList();
        }

        void RefreshHome()
        {
            var running = app.Store.Running;
            var projects = app.Store.Trackable;
            QuickStartList.ItemsSource = projects.Select(p => new ChipRow
            {
                Id = p.Id,
                Name = app.Store.FullName(p),
                Brush = Ui.BrushOf(p.Color),
                Appearance = running != null && running.ProjectId == p.Id
                    ? UiControls.ControlAppearance.Primary
                    : UiControls.ControlAppearance.Secondary
            }).ToList();
            // the team projects, one group per team (never mixed with the personal ones); one timer for all
            var teams = app.Store.Teams.Select(t =>
            {
                var sub = t.ReadOnly ? Loc.T("TeamReadOnly") : t.Projects.Count == 0 ? Loc.T("NoTeamProjects") : null;
                return new TeamChips
                {
                    Title = t.Name,
                    Subtitle = sub,
                    SubtitleVisibility = sub == null ? Visibility.Collapsed : Visibility.Visible,
                    Chips = app.Store.TeamTrackable(t).Select(p => new ChipRow
                    {
                        Id = p.Id,
                        TeamId = t.Id,
                        Enabled = !t.ReadOnly,
                        Name = app.Store.FullName(p),
                        Brush = Ui.BrushOf(p.Color),
                        Appearance = running != null && running.TeamId == t.Id && running.ProjectId == p.Id
                            ? UiControls.ControlAppearance.Primary
                            : UiControls.ControlAppearance.Secondary
                    }).ToList(),
                };
            }).ToList();
            TeamQuickStartList.ItemsSource = teams;
            NoProjectsHome.Visibility = projects.Count == 0 && teams.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

            var today = DateTime.Today;
            var rows = app.Store.AllMine
                .Where(e => (e.End ?? DateTime.Now) > today)
                .OrderByDescending(e => e.Start)
                .Select(e =>
                {
                    var p = app.Store.ProjectOf(e);
                    var team = app.Store.Team(e.TeamId);
                    var shown = (e.End ?? DateTime.Now) - (e.Start > today ? e.Start : today); // today's part
                    return new TodayRow
                    {
                        Id = e.Id,
                        AmountText = AmountOf(e, shown),
                        AmountIsCost = app.Store.EntryRate(e)?.IsCost == true,
                        Note = e.Note,
                        Name = (team != null ? team.Name + " › " : "") + (app.Store.FullName(p) ?? "?"),
                        Brush = Ui.BrushOf(p?.Color),
                        RangeText = e.Start.ToString("HH:mm:ss") + "  →  " + (e.End.HasValue ? e.End.Value.ToString("HH:mm:ss") : Loc.T("RunningShort")),
                        DurationText = Fmt.Long((e.End ?? DateTime.Now) - e.Start)
                    };
                }).ToList();
            TodayList.ItemsSource = rows;
            NothingTodayText.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        /// <summary>Amount of an entry for a duration ("200 CHF"), or null (no rate, or amounts hidden).</summary>
        string AmountOf(TimeEntry e, TimeSpan duration)
        {
            if (!app.Store.ShowAmounts) return null;
            var v = app.Store.EntryValue(e, duration);
            return v == null ? null : Money.Format(v.Value.Cents, v.Value.Currency);
        }

        /// <summary>Called every second: clock, hero colours, today's total.</summary>
        public void UpdateTimer()
        {
            var r = app.Store.Running;
            var now = DateTime.Now;
            var mine = app.Store.AllMine.ToList(); // personal and team: all my time today
            double todaySeconds = Stats.Total(mine, now.Date, now.Date.AddDays(1), now);
            TodayTotalText.Text = Loc.F("TodayTotalFmt", Fmt.Long(TimeSpan.FromSeconds(todaySeconds)));
            if (app.Store.ShowAmounts)
            {
                var todayValue = Money.Format(app.Store.ValueIn(now.Date, now.Date.AddDays(1), now, null, mine), true);
                if (todayValue.Length > 0) TodayTotalText.Text += " · " + todayValue;
            }
            var runningAmount = r == null ? null : AmountOf(r, now - r.Start);
            TimerAmount.Text = runningAmount ?? "";
            TimerAmount.Visibility = runningAmount == null ? Visibility.Collapsed : Visibility.Visible;

            if (r == null)
            {
                TimerClock.Text = "00:00:00";
                TimerClock.Opacity = 0.35;
                // say which project Start will start, with its colour
                var next = app.Store.NextProject;
                if (next == null) TimerText.Text = Loc.T("NoTimer");
                else
                {
                    TimerText.Inlines.Clear();
                    TimerText.Inlines.Add(new Run("● ") { Foreground = Ui.BrushOf(next.Color) });
                    TimerText.Inlines.Add(new Run(app.Store.FullName(next)));
                }
                StartStopButton.Content = Loc.T("Start");
                StartStopButton.Appearance = UiControls.ControlAppearance.Primary;
                StartStopButton.Icon = new UiControls.SymbolIcon { Symbol = UiControls.SymbolRegular.Play24 };
                Hero.SetResourceReference(Border.BackgroundProperty, "CardBackgroundFillColorDefaultBrush");
                HeroText.ClearValue(TextElement.ForegroundProperty);
            }
            else
            {
                var p = app.Store.ProjectOf(r);
                TimerClock.Text = Fmt.Clock(now - r.Start);
                TimerClock.Opacity = 1;
                TimerText.Text = Loc.F("RunningFmt", app.Store.FullName(p));
                StartStopButton.Content = Loc.T("Stop");
                StartStopButton.Appearance = UiControls.ControlAppearance.Danger;
                StartStopButton.Icon = new UiControls.SymbolIcon { Symbol = UiControls.SymbolRegular.Stop24 };
                var c = Ui.ColorOf(p?.Color);
                Hero.Background = new LinearGradientBrush(c, Ui.Darken(c, 0.55), new Point(0, 0), new Point(1, 1));
                TextElement.SetForeground(HeroText, Brushes.White);
            }

            // the running entry in the Today and project lists: its duration and amount grow
            if (r != null)
            {
                foreach (var row in (TodayList.ItemsSource as IEnumerable<TodayRow>) ?? Enumerable.Empty<TodayRow>())
                    if (row.Id == r.Id)
                    {
                        row.DurationText = Fmt.Long(now - r.Start);
                        row.AmountText = AmountOf(r, now - (r.Start > now.Date ? r.Start : now.Date)); // today's part, as in RefreshHome
                    }
                foreach (var row in (EntriesList.ItemsSource as IEnumerable<EntryRow>) ?? Enumerable.Empty<EntryRow>())
                    if (row.Id == r.Id)
                    {
                        row.DurationText = Fmt.Long(now - r.Start);
                        row.AmountText = AmountOf(r, now - r.Start);
                    }
            }

            // the calendar draws a running entry up to now: redraw it every minute
            if (page == "calendar" && r != null && now.Second == 0) RefreshCalendar();
        }

        // ============================================================ statistics

        void UpdatePeriodButtons()
        {
            foreach (var b in new[] { Period7, Period30, Period365, PeriodAll })
                b.Appearance = int.Parse((string)b.Tag) == periodDays
                    ? UiControls.ControlAppearance.Primary
                    : UiControls.ControlAppearance.Secondary;
        }

        void UpdateGroupButtons()
        {
            GroupByProject.Appearance = statsByFolder ? UiControls.ControlAppearance.Secondary : UiControls.ControlAppearance.Primary;
            GroupByFolder.Appearance = statsByFolder ? UiControls.ControlAppearance.Primary : UiControls.ControlAppearance.Secondary;
        }

        void Group_Click(object sender, RoutedEventArgs e)
        {
            statsByFolder = (string)((FrameworkElement)sender).Tag == "folders";
            UpdateGroupButtons();
            RefreshStats();
        }

        void Mode_Click(object sender, RoutedEventArgs e)
        {
            statsMoney = (string)((FrameworkElement)sender).Tag == "money";
            RefreshStats();
        }

        void StatsCurrency_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (refreshing || app?.Store == null) return;
            if (StatsCurrencyBox.SelectedItem is ComboBoxItem item && (string)item.Tag != statsCurrency)
            {
                statsCurrency = (string)item.Tag;
                RefreshStats();
            }
        }

        void Period_Click(object sender, RoutedEventArgs e)
        {
            periodDays = int.Parse((string)((FrameworkElement)sender).Tag);
            UpdatePeriodButtons();
            RefreshStats();
        }

        void RefreshStats()
        {
            var now = DateTime.Now;
            var entries = app.Store.Data.Entries;
            var order = app.Store.Ordered();
            var to = now.Date.AddDays(1);

            // by folder: the time of a project in a folder counts for its folder
            bool hasFolders = order.Any(p => p.IsFolder);
            GroupButtons.Visibility = hasFolders ? Visibility.Visible : Visibility.Collapsed;
            bool byFolder = statsByFolder && hasFolders;
            string KeyOf(string id) => byFolder ? (app.Store.Find(id)?.ParentId ?? id) : id;

            bool monthly = periodDays == 365 || periodDays == 0;
            DateTime from;
            if (periodDays == 7 || periodDays == 30) from = now.Date.AddDays(-(periodDays - 1));
            else if (periodDays == 365) from = Stats.StartOfMonth(now).AddMonths(-11);
            else from = Stats.StartOfMonth(entries.Count == 0 ? now : entries.Min(x => x.Start));

            // ---- time or money: the same charts in amounts (hourly rates), one currency at a time
            // (never CHF + EUR). Costs count as negative: below the zero line in the columns.
            var currencies = app.Store.ShowAmounts
                ? entries.Select(e => app.Store.EntryRate(e)?.Currency).Where(c => c != null)
                    .Distinct().OrderBy(c => c, StringComparer.Ordinal).ToList()
                : new List<string>();
            bool money = statsMoney && currencies.Count > 0;
            string currency = currencies.Contains(statsCurrency) ? statsCurrency
                : currencies.Contains(app.Store.Data.Settings.Currency) ? app.Store.Data.Settings.Currency
                : currencies.FirstOrDefault();
            StatsModeButtons.Visibility = currencies.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            ModeTime.Appearance = money ? UiControls.ControlAppearance.Secondary : UiControls.ControlAppearance.Primary;
            ModeMoney.Appearance = money ? UiControls.ControlAppearance.Primary : UiControls.ControlAppearance.Secondary;
            bool wasRefreshing = refreshing;
            refreshing = true;
            StatsCurrencyBox.Items.Clear();
            foreach (var c in currencies) StatsCurrencyBox.Items.Add(new ComboBoxItem { Content = c, Tag = c });
            StatsCurrencyBox.SelectedItem = StatsCurrencyBox.Items.Cast<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == currency);
            refreshing = wasRefreshing;
            StatsCurrencyBox.Visibility = money && currencies.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
            ByProjectTitle.Text = Loc.T(money ? "ChartByProjectMoney" : "ChartByProject");
            ByWeekdayTitle.Text = Loc.T(money ? "ChartByWeekdayMoney" : "ChartByWeekday");
            HistoryTitle.Text = Loc.T(money ? "ChartHistoryMoney" : "ChartHistory");
            MoneyHistoryHint.Visibility = money ? Visibility.Visible : Visibility.Collapsed;

            // What a piece of an entry counts for: seconds, or signed cents in the chosen currency.
            double Measure(TimeEntry e, double seconds)
            {
                if (!money) return seconds;
                var v = app.Store.EntryValue(e, TimeSpan.FromSeconds(seconds));
                return v != null && v.Value.Currency == currency ? v.Value.Cents : 0;
            }
            string F(double v) => money ? Money.Format((long)Math.Round(v), currency) : Fmt.Short(TimeSpan.FromSeconds(v));
            string FSigned(double v) => money ? Money.Format((long)Math.Round(v), currency, true) : Fmt.Short(TimeSpan.FromSeconds(v));

            // chunks of entries per day; Seconds holds the measure (seconds, or cents in money)
            var chunks = new List<DayChunk>();
            foreach (var e in entries)
                foreach (var c in Stats.Split(new[] { e }, from, to, now))
                {
                    double m = Measure(e, c.Seconds);
                    if (m != 0) chunks.Add(new DayChunk { Day = c.Day, ProjectId = KeyOf(c.ProjectId), Seconds = m });
                }
            int ProjectOrder(string id) => order.FindIndex(p => p.Id == id);
            Brush BrushFor(string id) => Ui.BrushOf(app.Store.Find(id)?.Color);
            string NameFor(string id) => app.Store.Find(id)?.Name ?? "?";

            // ---- key figures
            int activeDays = chunks.Select(c => c.Day).Distinct().Count();
            double average = activeDays == 0 ? 0 : chunks.Sum(c => c.Seconds) / activeDays;
            var byProject = chunks.GroupBy(c => c.ProjectId)
                .Select(g => new { Id = g.Key, Seconds = g.Sum(c => c.Seconds) })
                .Where(x => x.Seconds != 0)
                .OrderByDescending(x => Math.Abs(x.Seconds)).ToList();
            var top = byProject.FirstOrDefault();

            // amounts in time mode (all currencies): null when hidden or none
            bool amounts = app.Store.ShowAmounts;
            string ValueText(DateTime a, DateTime b, Func<TimeEntry, bool> filter = null)
            {
                if (!amounts) return null;
                var text = Money.Format(app.Store.ValueIn(a, b, now, filter), true);
                return text.Length == 0 ? null : text;
            }
            // money in the chosen currency inside [a, b): income, costs (negative), seconds that earned the income
            (long Income, long Costs, double IncomeSeconds) MoneyIn(DateTime a, DateTime b)
            {
                long income = 0, costs = 0;
                double incomeSeconds = 0;
                foreach (var e in entries)
                {
                    var s = e.Start > a ? e.Start : a;
                    var end = e.End ?? now;
                    if (end > b) end = b;
                    if (end <= s) continue;
                    var r = app.Store.EntryRate(e);
                    if (r == null || r.Currency != currency) continue;
                    long v = Money.Value(r, end - s);
                    if (r.IsCost) costs += v;
                    else
                    {
                        income += v;
                        incomeSeconds += (end - s).TotalSeconds;
                    }
                }
                return (income, costs, incomeSeconds);
            }
            string Time(DateTime a) => Fmt.Short(TimeSpan.FromSeconds(Stats.Total(entries, a, to, now)));

            KpiGrid.Children.Clear();
            if (money)
            {
                string Net(DateTime a) { var m = MoneyIn(a, to); return Money.Format(m.Income + m.Costs, currency, true); }
                KpiGrid.Children.Add(Kpi(Loc.T("Today"), Net(now.Date), Time(now.Date), null));
                KpiGrid.Children.Add(Kpi(Loc.T("ThisWeek"), Net(Stats.StartOfWeek(now)), Time(Stats.StartOfWeek(now)), null));
                KpiGrid.Children.Add(Kpi(Loc.T("ThisMonth"), Net(Stats.StartOfMonth(now)), Time(Stats.StartOfMonth(now)), null));
                KpiGrid.Children.Add(Kpi(Loc.T("DailyAverage"), FSigned(average), Loc.T("DailyAverageHint"), null));
                var p = MoneyIn(from, to);
                KpiGrid.Children.Add(Kpi(Loc.T("StatIncome"), Money.Format(p.Income, currency), null, null));
                KpiGrid.Children.Add(Kpi(Loc.T("StatCosts"), Money.Format(p.Costs, currency), null, null));
                KpiGrid.Children.Add(Kpi(Loc.T("Balance"), Money.Format(p.Income + p.Costs, currency, true), Loc.T("BalanceHint"), null));
                // real average hourly rate: income over the hours that earned it
                KpiGrid.Children.Add(Kpi(Loc.T("StatRealRate"),
                    p.IncomeSeconds > 0 ? Money.Format((long)Math.Round(p.Income * 3600 / p.IncomeSeconds), currency) + " / h" : "—",
                    Loc.T("StatRealRateHint"), null));
            }
            else
            {
                KpiGrid.Children.Add(Kpi(Loc.T("Today"), Time(now.Date), ValueText(now.Date, to), null));
                KpiGrid.Children.Add(Kpi(Loc.T("ThisWeek"), Time(Stats.StartOfWeek(now)), ValueText(Stats.StartOfWeek(now), to), null));
                KpiGrid.Children.Add(Kpi(Loc.T("ThisMonth"), Time(Stats.StartOfMonth(now)), ValueText(Stats.StartOfMonth(now), to), null));
                KpiGrid.Children.Add(Kpi(Loc.T("DailyAverage"), F(average), Loc.T("DailyAverageHint"), null));
            }
            KpiGrid.Children.Add(top == null
                ? Kpi(Loc.T("TopProject"), "—", null, null)
                : Kpi(Loc.T("TopProject"), NameFor(top.Id), F(top.Seconds), BrushFor(top.Id)));
            if (!money)
            {
                var balance = ValueText(from, to);
                if (balance != null) KpiGrid.Children.Add(Kpi(Loc.T("Balance"), balance, Loc.T("BalanceHint"), null));
            }
            int kpiRows = KpiGrid.Children.Count > 6 ? 2 : 1;
            KpiGrid.Rows = kpiRows;
            KpiGrid.Columns = (KpiGrid.Children.Count + kpiRows - 1) / kpiRows;
            foreach (var k in KpiGrid.Children.OfType<FrameworkElement>())
                k.Margin = new Thickness(6, 0, 6, kpiRows > 1 ? 12 : 0);

            // ---- per project
            // by project: folders with the total of their projects, their projects indented underneath
            Charts.Bar BarFor(string id, double value, int level, bool isGroup) => new Charts.Bar
            {
                Label = NameFor(id),
                Value = Math.Abs(value),
                Brush = BrushFor(id),
                ValueText = F(value),
                Negative = value < 0,
                // time mode: the amount of the project, or of a folder's projects (by folder: everything counted for it)
                Amount = money ? null : ValueText(from, to, e => e.ProjectId == id || KeyOf(e.ProjectId) == id || app.Store.Find(e.ProjectId)?.ParentId == id),
                Level = level,
                IsGroup = isGroup
            };
            var bars = new List<Charts.Bar>();
            if (byFolder)
                bars.AddRange(byProject.Select(x => BarFor(x.Id, x.Seconds, 0, app.Store.IsFolder(x.Id))));
            else
            {
                var groups = byProject
                    .GroupBy(x => app.Store.Find(x.Id)?.ParentId ?? x.Id)
                    .Select(g => new { Id = g.Key, Seconds = g.Sum(x => x.Seconds), Items = g.ToList() })
                    .OrderByDescending(g => Math.Abs(g.Seconds));
                foreach (var g in groups)
                {
                    if (!app.Store.IsFolder(g.Id))
                    {
                        bars.Add(BarFor(g.Id, g.Seconds, 0, false));
                        continue;
                    }
                    bars.Add(BarFor(g.Id, g.Seconds, 0, true));
                    foreach (var x in g.Items.OrderByDescending(x => Math.Abs(x.Seconds)))
                        bars.Add(BarFor(x.Id, x.Seconds, 1, false));
                }
            }
            ByProjectChart.Content = bars.Count == 0
                ? (object)Ui.Caption(Loc.T("NoData"))
                : Charts.HorizontalBars(bars);

            List<Charts.Segment> Segments(IEnumerable<DayChunk> cs) => cs
                .GroupBy(c => c.ProjectId)
                .OrderBy(g => ProjectOrder(g.Key))
                .Select(g => new Charts.Segment { Value = g.Sum(c => c.Seconds), Brush = BrushFor(g.Key) })
                .ToList();
            UIElement ColumnsChart(IList<Charts.Column> cols, double height, Func<int, bool> showLabel = null) =>
                money ? Charts.SignedColumns(cols, height, showLabel) : Charts.Columns(cols, height, showLabel);
            // tooltip of a column: duration, or net amount (income · costs)
            string ColumnValue(List<Charts.Segment> segs) => !money
                ? F(segs.Sum(s => s.Value))
                : FSigned(segs.Sum(s => s.Value)) + "  (" + F(segs.Where(s => s.Value > 0).Sum(s => s.Value))
                  + " · " + F(segs.Where(s => s.Value < 0).Sum(s => s.Value)) + ")";

            // ---- by weekday (Monday first)
            var names = Loc.Culture.DateTimeFormat.AbbreviatedDayNames; // Sunday first
            var weekdayCols = new List<Charts.Column>();
            double bestDay = 0;
            for (int d = 0; d < 7; d++)
            {
                var dayChunks = chunks.Where(c => Stats.WeekdayIndex(c.Day) == d).ToList();
                double total = dayChunks.Sum(c => c.Seconds);
                int occurrences = 0;
                for (var day = from; day < to; day = day.AddDays(1))
                    if (Stats.WeekdayIndex(day) == d) occurrences++;
                string name = names[(d + 1) % 7];
                weekdayCols.Add(new Charts.Column
                {
                    Label = name,
                    Segments = Segments(dayChunks),
                    Tip = Loc.F("WeekdayTipFmt", name, FSigned(total), FSigned(occurrences == 0 ? 0 : total / occurrences))
                });
                bestDay = Math.Max(bestDay, total);
            }
            foreach (var col in weekdayCols) col.Strong = bestDay > 0 && Math.Abs(col.Total - bestDay) < 0.5;
            ByWeekdayChart.Content = chunks.Count == 0
                ? (object)Ui.Caption(Loc.T("NoData"))
                : ColumnsChart(weekdayCols, 160);

            // ---- history (days, or months for long periods)
            var historyCols = new List<Charts.Column>();
            if (!monthly)
            {
                for (var day = from; day < to; day = day.AddDays(1))
                {
                    var d0 = day;
                    var segs = Segments(chunks.Where(c => c.Day == d0));
                    historyCols.Add(new Charts.Column
                    {
                        Label = periodDays == 7 ? day.ToString("ddd dd", Loc.Culture) : day.Day.ToString(),
                        Segments = segs,
                        Strong = day == now.Date,
                        Tip = Loc.F("DayTipFmt", day.ToString("dddd dd MMMM", Loc.Culture), ColumnValue(segs))
                    });
                }
            }
            else
            {
                for (var m = Stats.StartOfMonth(from); m < to; m = m.AddMonths(1))
                {
                    var m0 = m;
                    var segs = Segments(chunks.Where(c => c.Day.Year == m0.Year && c.Day.Month == m0.Month));
                    historyCols.Add(new Charts.Column
                    {
                        Label = m.ToString(m.Month == 1 || periodDays == 0 && historyCols.Count == 0 ? "MMM yy" : "MMM", Loc.Culture),
                        Segments = segs,
                        Strong = m.Year == now.Year && m.Month == now.Month,
                        Tip = Loc.F("DayTipFmt", m.ToString("MMMM yyyy", Loc.Culture), ColumnValue(segs))
                    });
                }
            }
            int labelEvery = historyCols.Count > 40 ? 6 : historyCols.Count > 14 ? 5 : 1;
            int last = historyCols.Count - 1;
            HistoryChart.Content = chunks.Count == 0
                ? (object)Ui.Caption(Loc.T("NoData"))
                : ColumnsChart(historyCols, 200, i => i % labelEvery == 0 || i == last);
        }

        static UIElement Kpi(string title, string value, string hint, Brush dot)
        {
            var panel = new StackPanel();
            panel.Children.Add(new TextBlock { Text = title, FontSize = 12, Opacity = 0.65 });
            var valueRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
            if (dot != null)
                valueRow.Children.Add(new Ellipse
                {
                    Width = 10, Height = 10, Fill = dot,
                    Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center
                });
            valueRow.Children.Add(new TextBlock
            {
                Text = value,
                FontSize = 24,
                FontWeight = FontWeights.SemiBold,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            panel.Children.Add(valueRow);
            if (hint != null)
                panel.Children.Add(new TextBlock { Text = hint, FontSize = 12, Opacity = 0.55, Margin = new Thickness(0, 2, 0, 0) });

            var card = new Border
            {
                CornerRadius = new CornerRadius(12),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(18, 16, 18, 16),
                Margin = new Thickness(6, 0, 6, 0),
                Child = panel
            };
            card.SetResourceReference(Border.BackgroundProperty, "CardBackgroundFillColorDefaultBrush");
            card.SetResourceReference(Border.BorderBrushProperty, "CardStrokeColorDefaultBrush");
            return card;
        }

        // ============================================================ settings page

        public void RefreshSettings()
        {
            refreshing = true;
            foreach (ComboBoxItem item in LanguageBox.Items)
                if ((string)item.Tag == Loc.Lang) LanguageBox.SelectedItem = item;
            var st = app.Store.Data.Settings;
            RotationSlider.Value = st.StepsPerTurn;
            MinEntrySlider.Value = st.MinEntrySeconds;
            TapSlider.Value = st.TapMinMs;
            TapValue.Text = Loc.F("MsFmt", st.TapMinMs);
            RotationValue.Text = Loc.F("PerTurnFmt", st.StepsPerTurn);
            MinEntryValue.Text = st.MinEntrySeconds == 0 ? Loc.T("Off") : Loc.F("SecondsFmt", st.MinEntrySeconds);
            GraceSlider.Value = st.GraceSeconds;
            GraceValue.Text = st.GraceSeconds == 0 ? Loc.T("Off") : Loc.F("SecondsFmt", st.GraceSeconds);
            IdleSlider.Value = st.IdleMinutes;
            IdleValue.Text = st.IdleMinutes == 0 ? Loc.T("Off") : Loc.F("MinutesFmt", st.IdleMinutes);
            CurrencyBox.Items.Clear();
            foreach (var c in Money.Currencies.Contains(st.Currency) ? Money.Currencies : Money.Currencies.Append(st.Currency))
                CurrencyBox.Items.Add(new ComboBoxItem { Content = c, Tag = c });
            CurrencyBox.SelectedItem = CurrencyBox.Items.Cast<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == st.Currency);
            HideAmountsToggle.IsChecked = st.HideAmounts;
            WidgetToggle.IsChecked = st.ShowWidget;
            ThemeBox.Items.Clear();
            foreach (var th in AppSettings.Themes)
                ThemeBox.Items.Add(new ComboBoxItem { Content = Loc.T("Theme_" + th), Tag = th });
            ThemeBox.SelectedItem = ThemeBox.Items.Cast<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == st.Theme);
            try { StartupToggle.IsChecked = StartupHelper.IsEnabled(); } catch { }
            AutoUpdateToggle.IsChecked = st.CheckUpdates;
            refreshing = false;
            RefreshUpdate();
            RefreshSync();
            RefreshCube();
        }

        // ------------------------------------------------------------ Timeular cube

        /// <summary>The faces are being assigned: the settings page is in front. Flips then only show which face is up.</summary>
        public bool CubeSetupActive => page == "settings" && IsVisible && IsActive && WindowState != WindowState.Minimized;

        bool cubeRefreshing;
        /// <summary>Projects offered and folder faces when the rows were built (rebuilt only when it changes,
        /// so that a list being opened is not closed by a refresh).</summary>
        string cubeOptionsSig;

        /// <summary>One line of the cube card: a face at the first level (FolderFace null) or inside a folder face.</summary>
        sealed class CubeRow
        {
            public int Face;
            public int? FolderFace;
            public TextBlock Label;
            public ComboBox Combo;
        }
        readonly List<CubeRow> cubeRows = new List<CubeRow>();

        // Keys of the lists: "" = no project; "p:<id>" = personal project or folder; "t<team>:<id>" = team project or folder
        static string CubeKey(string projectId, int? teamId) =>
            projectId == null ? "" : teamId == null ? "p:" + projectId : "t" + teamId + ":" + projectId;

        static (string ProjectId, int? TeamId) ParseCubeKey(string key)
        {
            int colon = key?.IndexOf(':') ?? -1;
            if (string.IsNullOrEmpty(key) || colon < 0) return (null, null);
            int? teamId = key[0] == 't' && int.TryParse(key.Substring(1, colon - 1), out int tid) ? tid : (int?)null;
            return (key.Substring(colon + 1), teamId);
        }

        string CubeKeyOf(CubeFace map) =>
            map == null || app.Store.FindIn(map.TeamId, map.ProjectId) == null ? "" : CubeKey(map.ProjectId, map.TeamId);

        /// <summary>Cube card of the settings: switch, status, one project list per face, and for a folder face
        /// the projects of the other faces inside that folder.</summary>
        void RefreshCube()
        {
            var st = app.Store.Data.Settings;
            cubeRefreshing = true;
            try
            {
                CubeToggle.IsChecked = st.TimeularEnabled;
                CubePanel.Visibility = st.TimeularEnabled ? Visibility.Visible : Visibility.Collapsed;
                if (!st.TimeularEnabled) return;

                // first level: projects and folders
                var options = new List<(string Key, string Label)> { ("", Loc.T("CubeNone")) };
                foreach (var p in app.Store.Ordered())
                    options.Add((CubeKey(p.Id, null), p.IsFolder ? "📁 " + p.Name : app.Store.FullName(p)));
                foreach (var t in app.Store.Teams.Where(t => app.Store.CanTrackIn(t.Id)))
                    foreach (var p in app.Store.TeamOrdered(t))
                        options.Add((CubeKey(p.Id, t.Id), t.Name + " · " + (p.IsFolder ? "📁 " + p.Name : app.Store.FullName(p))));

                // folder faces and the projects of their folder
                var folders = new Dictionary<int, (Project Folder, List<(string Key, string Label)> Options)>();
                foreach (var map in st.TimeularFaces)
                {
                    var f = app.Store.FindIn(map.TeamId, map.ProjectId);
                    if (f == null || !f.IsFolder || map.Face < 1 || map.Face > 8) continue;
                    var inner = new List<(string Key, string Label)> { ("", Loc.T("CubeNone")) };
                    foreach (var p in app.Store.ChildrenIn(map.TeamId, f.Id).Where(p => !p.IsFolder))
                        inner.Add((CubeKey(p.Id, map.TeamId), p.Name));
                    folders[map.Face] = (f, inner);
                }

                var sig = Loc.Lang + "\u0002" + string.Join("\u0001", options.Select(o => o.Key + "=" + o.Label)) + "\u0002"
                          + string.Join("\u0002", folders.OrderBy(x => x.Key).Select(x =>
                                x.Key + ":" + x.Value.Folder.Name + "=" + string.Join("\u0001", x.Value.Options.Select(o => o.Key + "=" + o.Label))));
                if (sig != cubeOptionsSig)
                {
                    cubeOptionsSig = sig;
                    CubeFacesPanel.Children.Clear();
                    cubeRows.Clear();
                    for (int f = 1; f <= 8; f++)
                    {
                        AddCubeRow(CubeFacesPanel, f, null, options, 340);
                        if (!folders.TryGetValue(f, out var fo)) continue;
                        var box = new StackPanel { Margin = new Thickness(28, 2, 0, 10) };
                        box.Children.Add(new TextBlock
                        {
                            Text = Loc.F("CubeInsideFmt", fo.Folder.Name),
                            Style = (Style)FindResource("Caption"),
                            Margin = new Thickness(0, 0, 0, 6),
                        });
                        for (int g = 1; g <= 8; g++)
                            if (g != f) AddCubeRow(box, g, f, fo.Options, 312);
                        CubeFacesPanel.Children.Add(box);
                    }
                }

                foreach (var row in cubeRows)
                {
                    CubeFace map;
                    if (row.FolderFace == null) map = st.TimeularFaces.FirstOrDefault(x => x.Face == row.Face);
                    else map = st.TimeularFaces.FirstOrDefault(x => x.Face == row.FolderFace)?.Inside?.FirstOrDefault(x => x.Face == row.Face);
                    var key = CubeKeyOf(map);
                    row.Combo.SelectedItem = row.Combo.Items.Cast<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == key)
                                             ?? row.Combo.Items[0];
                }
            }
            finally
            {
                cubeRefreshing = false;
            }
            RefreshCubeStatus();
        }

        void AddCubeRow(Panel parent, int face, int? folderFace, List<(string Key, string Label)> options, double width)
        {
            var dock = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
            var combo = new ComboBox { Width = width, VerticalAlignment = VerticalAlignment.Center };
            foreach (var o in options) combo.Items.Add(new ComboBoxItem { Content = o.Label, Tag = o.Key });
            var row = new CubeRow { Face = face, FolderFace = folderFace, Combo = combo };
            combo.Tag = row;
            combo.SelectionChanged += CubeFace_SelectionChanged;
            DockPanel.SetDock(combo, Dock.Right);
            row.Label = new TextBlock { VerticalAlignment = VerticalAlignment.Center };
            dock.Children.Add(combo);
            dock.Children.Add(row.Label);
            parent.Children.Add(dock);
            cubeRows.Add(row);
        }

        /// <summary>Status line of the cube and the face on top, highlighted.</summary>
        void RefreshCubeStatus()
        {
            if (CubePanel.Visibility != Visibility.Visible) return;
            int? top = app.CubeTopFace, inFolder = app.CubeFolderFace;
            var status = Loc.T(cubeConnected == true ? "CubeConnected" : "CubeSearching");
            if (cubeConnected != true) status += " · " + Loc.T("CubeSearchHint");
            else if (top == 0) status += " · " + Loc.T("CubeOnDock");
            CubeStatusText.Text = status;
            // While the faces are being set (this page in front), flips do not enter folders: the face on top is then
            // highlighted in every list, the first level and each folder. Otherwise only where the cube really is.
            bool setup = CubeSetupActive;
            foreach (var row in cubeRows)
            {
                bool up = cubeConnected == true && top == row.Face
                          && (setup || (row.FolderFace == null ? inFolder == null || inFolder == row.Face : inFolder == row.FolderFace));
                row.Label.Text = Loc.F("CubeFaceFmt", row.Face) + (up ? "   ▲ " + Loc.T("CubeOnTop") : "");
                row.Label.FontWeight = up ? FontWeights.SemiBold : FontWeights.Normal;
                if (up) row.Label.Foreground = GreenBrush; else row.Label.ClearValue(TextBlock.ForegroundProperty);
            }
        }

        /// <summary>The cube was flipped (or read again).</summary>
        public void CubeFaceChanged() => RefreshCubeStatus();

        // the highlight depends on whether the settings are in front (CubeSetupActive)
        protected override void OnActivated(EventArgs e)
        {
            base.OnActivated(e);
            RefreshCubeStatus();
        }

        protected override void OnDeactivated(EventArgs e)
        {
            base.OnDeactivated(e);
            RefreshCubeStatus();
        }

        void CubeToggle_Changed(object sender, RoutedEventArgs e)
        {
            if (cubeRefreshing || app?.Store == null) return;
            app.SetCubeEnabled(CubeToggle.IsChecked == true);
        }

        void CubeForget_Click(object sender, RoutedEventArgs e) => app.ForgetCube();

        void CubeFace_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (cubeRefreshing || app?.Store == null) return;
            var combo = (ComboBox)sender;
            var row = (CubeRow)combo.Tag;
            var (projectId, teamId) = ParseCubeKey((combo.SelectedItem as ComboBoxItem)?.Tag as string);
            if (row.FolderFace == null) app.SetCubeFace(row.Face, projectId, teamId);
            else app.SetCubeFolderFace(row.FolderFace.Value, row.Face, projectId, teamId);
            // a face may have become (or stopped being) a folder: its inner lines appear or go, once this event is over
            Dispatcher.BeginInvoke(new Action(RefreshCube));
        }

        // ------------------------------------------------------------ account and sync

        bool signingIn;
        string signInError;

        public void RefreshSync()
        {
            var st = app.Store.Data.Sync;
            SignedOutPanel.Visibility = st.SignedIn ? Visibility.Collapsed : Visibility.Visible;
            SignedInPanel.Visibility = st.SignedIn ? Visibility.Visible : Visibility.Collapsed;

            if (!st.SignedIn)
            {
                SignInButton.IsEnabled = !signingIn && browserSignIn == null;
                SignInButton.Content = Loc.T(signingIn ? "SigningIn" : "SignIn");
                BrowserSignInButton.IsEnabled = !signingIn && browserSignIn == null;
                BrowserSignInButton.Content = Loc.T(browserSignIn != null ? "BrowserSignInWaiting" : "BrowserSignIn");
                BrowserSignInCancel.Visibility = browserSignIn != null ? Visibility.Visible : Visibility.Collapsed;
                // a sync that ended with "signed out" explains why
                var error = signInError ?? app.SyncError;
                SignInErrorText.Text = error ?? "";
                SignInErrorText.Visibility = error != null ? Visibility.Visible : Visibility.Collapsed;
                return;
            }

            SyncAccountText.Text = Loc.F("SignedInFmt", st.Email);
            SyncPlanText.Text = PlanText(app.Account);
            foreach (var t in app.Store.Teams) // the account's teams (managed on the website)
                SyncPlanText.Text += (SyncPlanText.Text.Length > 0 ? "\n" : "")
                    + Loc.F("TeamInfoFmt", t.Name, Loc.T(t.IsLeader ? "RoleLeader" : "RoleMember"))
                    + (t.ReadOnly ? " · " + Loc.T("TeamReadOnlyShort") : "");
            SyncPlanText.Visibility = SyncPlanText.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            SyncStatusText.Text = app.Syncing ? Loc.T("SyncInProgress")
                : app.SyncError ?? (st.LastSync == null ? Loc.T("SyncNever")
                    : Loc.F("SyncLastFmt", st.LastSync.Value.ToLocalTime().ToString("g", Loc.Culture)));
            SyncNowButton.IsEnabled = !app.Syncing;
            var server = SyncClient.Server(st);
            SyncServerText.Text = Loc.F("ServerFmt", server);
            SyncServerText.Visibility = server != SyncClient.DefaultServer ? Visibility.Visible : Visibility.Collapsed;
        }

        static string PlanText(AccountInfo a)
        {
            if (a == null) return "";
            string Date(string wire) => SyncClient.FromWire(wire)?.ToLocalTime().ToString("d", Loc.Culture) ?? "?";
            var sub = a.Subscription;
            if (sub != null && sub.Status == "past_due") return Loc.T("PlanPastDue");
            if (sub != null && (sub.Status == "active" || sub.Status == "trialing"))
                return Loc.F(sub.CancelAtPeriodEnd ? "PlanCancelsFmt" : "PlanActiveFmt", Date(sub.CurrentPeriodEnd));
            if (a.IsAdmin) return Loc.T("PlanAdmin");
            if (a.InTrial) return Loc.F("PlanTrialFmt", Date(a.TrialEndsAt));
            return Loc.T("PlanNone");
        }

        async void SignIn_Click(object sender, RoutedEventArgs e)
        {
            var email = SyncEmailBox.Text.Trim();
            var password = SyncPasswordBox.Password;
            if (signingIn || email.Length == 0 || password.Length == 0) return;
            signingIn = true;
            signInError = null;
            RefreshSync();
            try
            {
                await app.SignInAsync(SyncServerBox.Text, email, password);
                SyncPasswordBox.Password = "";
            }
            catch (ApiException ex)
            {
                signInError = ex.Code switch
                {
                    "bad_credentials" => Loc.T("SignInBadCredentials"),
                    "email_not_verified" => Loc.T("SignInNotVerified"),
                    "too_many_attempts" => Loc.T("SignInTooManyAttempts"),
                    "insecure_server" => Loc.T("SignInInsecureServer"),
                    _ when ex.Status == 429 => Loc.T("SyncThrottled"),
                    _ => Loc.F("SyncFailedFmt", ex.Code),
                };
            }
            catch (Exception)
            {
                signInError = Loc.T("SignInOffline");
            }
            signingIn = false;
            RefreshSync();
        }

        /// <summary>Set while waiting for the browser (cancel = stop waiting).</summary>
        System.Threading.CancellationTokenSource browserSignIn;

        async void BrowserSignIn_Click(object sender, RoutedEventArgs e)
        {
            if (signingIn || browserSignIn != null) return;
            browserSignIn = new System.Threading.CancellationTokenSource();
            signInError = null;
            RefreshSync();
            try
            {
                await app.SignInWithBrowserAsync(SyncServerBox.Text, browserSignIn.Token);
            }
            catch (ApiException ex)
            {
                signInError = ex.Code switch
                {
                    "denied" => Loc.T("BrowserSignInDenied"),
                    "timeout" => browserSignIn.IsCancellationRequested ? null : Loc.T("BrowserSignInTimeout"),
                    "insecure_server" => Loc.T("SignInInsecureServer"),
                    "bad_code" => Loc.T("BrowserSignInFailed"),
                    _ when ex.Status == 429 => Loc.T("SyncThrottled"),
                    _ => Loc.F("SyncFailedFmt", ex.Code),
                };
            }
            catch (Exception)
            {
                signInError = Loc.T("SignInOffline");
            }
            browserSignIn.Dispose();
            browserSignIn = null;
            RefreshSync();
        }

        void BrowserSignInCancel_Click(object sender, RoutedEventArgs e) => browserSignIn?.Cancel();

        void SyncPassword_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (e.Key == System.Windows.Input.Key.Enter) SignIn_Click(sender, e);
        }

        void CreateAccount_Click(object sender, RoutedEventArgs e) => App.OpenUrl(SyncClient.SiteUrl + "/register");

        void ManageAccount_Click(object sender, RoutedEventArgs e) => App.OpenUrl(SyncClient.SiteUrl + "/account");

        void SyncNow_Click(object sender, RoutedEventArgs e) => app.SyncNow();

        void SignOut_Click(object sender, RoutedEventArgs e)
        {
            signInError = null;
            app.SignOut();
        }

        public void RefreshUpdate()
        {
            var info = app.UpdateAvailable;
            string v = info?.Version.ToString(3);
            UpdateStatusText.Text = app.UpdateState switch
            {
                UpdateState.Checking => Loc.T("UpdChecking"),
                UpdateState.UpToDate => Loc.T("UpdUpToDate"),
                UpdateState.Available => Loc.F("UpdAvailableFmt", v),
                UpdateState.Downloading => Loc.F("UpdDownloadingFmt", v, (int)(app.UpdateProgress * 100)),
                UpdateState.Failed => app.UpdateError,
                _ => Loc.T(Updater.IsDevBuild ? "UpdDevBuild" : "UpdNotChecked"),
            };

            bool busy = app.UpdateState == UpdateState.Checking || app.UpdateState == UpdateState.Downloading;
            UpdateButton.IsEnabled = !busy;
            UpdateButton.Content = info == null ? Loc.T("UpdCheck")
                : Loc.T(Updater.CanSelfUpdate && info.AssetUrl != null ? "UpdInstall" : "UpdOpenPage");
            UpdateButton.Appearance = info != null ? UiControls.ControlAppearance.Primary : UiControls.ControlAppearance.Secondary;
            ReleaseNotesButton.Visibility = info != null ? Visibility.Visible : Visibility.Collapsed;
            UpdateProgressBar.Visibility = app.UpdateState == UpdateState.Downloading ? Visibility.Visible : Visibility.Collapsed;
            UpdateProgressBar.Value = app.UpdateProgress;
        }

        public void ShowPage(string tag)
        {
            foreach (var o in NavList.Items)
                if (o is ListBoxItem item && (string)item.Tag == tag) { NavList.SelectedItem = item; break; }
        }

        void AutoUpdateToggle_Changed(object sender, RoutedEventArgs e)
        {
            if (refreshing) return;
            app.SetCheckUpdates(AutoUpdateToggle.IsChecked == true);
        }

        void UpdateButton_Click(object sender, RoutedEventArgs e)
        {
            if (app.UpdateAvailable != null) app.InstallUpdate();
            else app.CheckForUpdates(true);
        }

        void ReleaseNotes_Click(object sender, RoutedEventArgs e) =>
            App.OpenUrl(app.UpdateAvailable?.PageUrl ?? Updater.ReleasesUrl);

        void Language_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (refreshing) return;
            if (LanguageBox.SelectedItem is ComboBoxItem item) app.SetLanguage((string)item.Tag);
        }

        void RotationSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (refreshing || app?.Store == null) return;
            app.UpdateSettings((int)RotationSlider.Value, app.Store.Data.Settings.MinEntrySeconds);
        }

        void TapSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (refreshing || app?.Store == null) return;
            app.SetTapMinMs((int)TapSlider.Value);
        }

        void MinEntrySlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (refreshing || app?.Store == null) return;
            app.UpdateSettings(app.Store.Data.Settings.StepsPerTurn, (int)MinEntrySlider.Value);
        }

        void GraceSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (refreshing || app?.Store == null) return;
            app.SetGraceSeconds((int)GraceSlider.Value);
        }

        void IdleSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (refreshing || app?.Store == null) return;
            // the label follows the slider at once; the value is saved (and synced) with it
            app.SetIdleMinutes((int)IdleSlider.Value);
        }

        void WidgetToggle_Changed(object sender, RoutedEventArgs e)
        {
            if (refreshing || app?.Store == null) return;
            app.SetShowWidget(WidgetToggle.IsChecked == true);
        }

        void ThemeBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (refreshing || app?.Store == null) return;
            if (ThemeBox.SelectedItem is ComboBoxItem item) app.SetTheme((string)item.Tag);
        }

        void CurrencyBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (refreshing || app?.Store == null) return;
            if (CurrencyBox.SelectedItem is ComboBoxItem item) app.SetCurrency((string)item.Tag);
        }

        void HideAmountsToggle_Changed(object sender, RoutedEventArgs e)
        {
            if (refreshing || app?.Store == null) return;
            app.SetHideAmounts(HideAmountsToggle.IsChecked == true);
        }

        void StartupToggle_Changed(object sender, RoutedEventArgs e)
        {
            if (refreshing) return;
            try { StartupHelper.Set(StartupToggle.IsChecked == true); }
            catch { RefreshSettings(); }
        }

        void GitHub_Click(object sender, RoutedEventArgs e)
        {
            try { Process.Start(new ProcessStartInfo("https://github.com/Nova-Chervet/tiller-reborn") { UseShellExecute = true }); }
            catch { }
        }

        // ============================================================ in-window dialog

        Task<string> AskAsync(string title, string message, string input, string primary,
                              bool danger = false, string color = null,
                              bool askParent = false, string parentId = null,
                              bool askRate = false, Project rateOf = null, bool rateForFolder = false)
        {
            // hourly rate (projects only)
            DialogRatePanel.Visibility = askRate ? Visibility.Visible : Visibility.Collapsed;
            DialogRateError.Visibility = Visibility.Collapsed;
            if (askRate)
            {
                // a project in a folder can take the folder's rate ("inherit"), have its own, or none at all
                dialogRateIsFolder = rateForFolder;
                var folder = rateForFolder ? null : app.Store.Find(parentId);
                if (folder != null && !folder.IsFolder) folder = null;
                string kind = Money.IsKind(rateOf?.RateKind) && rateOf.Rate != null ? rateOf.RateKind
                    : rateOf?.RateKind == Money.None || folder == null ? Money.None
                    : "inherit";
                DialogRateKind.Items.Clear();
                if (folder != null)
                {
                    var fr = app.Store.ProjectRate(folder);
                    DialogRateKind.Items.Add(new ComboBoxItem
                    {
                        Content = Loc.T("RateInherit") + " (" + (fr == null ? Loc.T("RateNone").ToLower(Loc.Culture) : Money.RateText(fr)) + ")",
                        Tag = "inherit",
                    });
                }
                DialogRateKind.Items.Add(new ComboBoxItem { Content = Loc.T("RateNone"), Tag = Money.None });
                DialogRateKind.Items.Add(new ComboBoxItem { Content = Loc.T("RateIncome"), Tag = Money.Income });
                DialogRateKind.Items.Add(new ComboBoxItem { Content = Loc.T("RateCost"), Tag = Money.Cost });
                DialogRateKind.SelectedItem = DialogRateKind.Items.Cast<ComboBoxItem>().First(i => (string)i.Tag == kind);
                DialogRateBox.Text = Money.IsKind(kind) ? Money.RateInput(rateOf.Rate) : "";
                var own = Money.IsKind(kind) ? rateOf.Currency : null;
                DialogRateHint.Text = Loc.T(rateForFolder ? "RateFolderHint" : "RateHint");
                var defaultCurrency = Money.IsCurrency(folder?.Currency) ? folder.Currency : app.Store.Data.Settings.Currency;
                DialogCurrency.Items.Clear();
                DialogCurrency.Items.Add(new ComboBoxItem { Content = Loc.F("CurrencyDefaultFmt", defaultCurrency), Tag = null });
                foreach (var c in Money.Currencies.Contains(own) || own == null ? Money.Currencies : Money.Currencies.Append(own))
                    DialogCurrency.Items.Add(new ComboBoxItem { Content = c, Tag = c });
                DialogCurrency.SelectedItem = DialogCurrency.Items.Cast<ComboBoxItem>().First(i => (string)i.Tag == own);
                UpdateRateFields();
            }

            // folder picker (only when there are folders to pick from)
            dialogParent = parentId;
            var folders = app.Store.Folders;
            DialogParentPanel.Visibility = askParent && folders.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            DialogParent.Items.Clear();
            if (askParent)
            {
                DialogParent.Items.Add(new ComboBoxItem { Content = Loc.T("NoFolder"), Tag = null });
                foreach (var f in folders)
                    DialogParent.Items.Add(new ComboBoxItem { Content = f.Name, Tag = f.Id });
                DialogParent.SelectedItem = DialogParent.Items.Cast<ComboBoxItem>()
                    .FirstOrDefault(i => (string)i.Tag == parentId) ?? DialogParent.Items[0];
            }

            dialogTcs?.TrySetResult(null);
            DialogTitle.Text = title;
            DialogMessage.Text = message ?? "";
            DialogMessage.Visibility = string.IsNullOrEmpty(message) ? Visibility.Collapsed : Visibility.Visible;
            DialogInput.Visibility = input == null ? Visibility.Collapsed : Visibility.Visible;
            DialogInput.Text = input ?? "";
            DialogColorsPanel.Visibility = color == null ? Visibility.Collapsed : Visibility.Visible;
            dialogColor = color;
            if (color != null) BuildColorSwatches();
            DialogPrimary.Content = primary;
            DialogPrimary.Appearance = danger ? UiControls.ControlAppearance.Danger : UiControls.ControlAppearance.Primary;
            DialogOverlay.Visibility = Visibility.Visible;
            dialogTcs = new TaskCompletionSource<string>();

            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (input != null) { DialogInput.Focus(); DialogInput.SelectAll(); }
                else DialogPrimary.Focus();
            }), DispatcherPriority.Input);

            return dialogTcs.Task;
        }

        void BuildColorSwatches()
        {
            DialogColors.Children.Clear();
            foreach (var hex in Palette.Colors)
            {
                bool selected = string.Equals(hex, dialogColor, StringComparison.OrdinalIgnoreCase);
                var swatch = new Ellipse
                {
                    Width = 28, Height = 28,
                    Fill = Ui.BrushOf(hex),
                    StrokeThickness = selected ? 3 : 0
                };
                if (selected) swatch.SetResourceReference(Shape.StrokeProperty, "TextFillColorPrimaryBrush");
                var button = new Button
                {
                    Content = swatch,
                    Tag = hex,
                    Margin = new Thickness(0, 0, 8, 8),
                    Padding = new Thickness(0),
                    Background = Brushes.Transparent,
                    BorderThickness = new Thickness(0),
                    Cursor = System.Windows.Input.Cursors.Hand,
                    Template = SwatchTemplate()
                };
                button.Click += (s, e) => { dialogColor = (string)((Button)s).Tag; BuildColorSwatches(); };
                DialogColors.Children.Add(button);
            }
        }

        /// <summary>Bare button template: just the content, no chrome.</summary>
        static ControlTemplate SwatchTemplate()
        {
            var t = new ControlTemplate(typeof(Button));
            t.VisualTree = new FrameworkElementFactory(typeof(ContentPresenter));
            return t;
        }

        void CloseDialog(string result)
        {
            DialogOverlay.Visibility = Visibility.Collapsed;
            var tcs = dialogTcs;
            dialogTcs = null;
            tcs?.TrySetResult(result);
        }

        void DialogRateKind_SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateRateFields();

        void UpdateRateFields()
        {
            bool on = Money.IsKind((DialogRateKind.SelectedItem as ComboBoxItem)?.Tag as string);
            DialogRateFields.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
            DialogRateHint.Visibility = on || dialogRateIsFolder ? Visibility.Visible : Visibility.Collapsed;
            DialogRateError.Visibility = Visibility.Collapsed;
        }

        void DialogPrimary_Click(object sender, RoutedEventArgs e)
        {
            if (DialogRatePanel.Visibility == Visibility.Visible)
            {
                dialogRateKind = (DialogRateKind.SelectedItem as ComboBoxItem)?.Tag as string;
                if (dialogRateKind == "inherit") dialogRateKind = null; // none of its own: the folder's
                dialogRate = null;
                dialogCurrency = null;
                if (Money.IsKind(dialogRateKind))
                {
                    if (!Money.TryParseRate(DialogRateBox.Text, out var rate))
                    {
                        DialogRateError.Text = Loc.T("RateInvalid");
                        DialogRateError.Visibility = Visibility.Visible;
                        DialogRateBox.Focus();
                        return; // the dialog stays open
                    }
                    dialogRate = rate;
                    dialogCurrency = (DialogCurrency.SelectedItem as ComboBoxItem)?.Tag as string;
                }
            }
            if (DialogParentPanel.Visibility == Visibility.Visible)
                dialogParent = (DialogParent.SelectedItem as ComboBoxItem)?.Tag as string;
            CloseDialog(DialogInput.Visibility == Visibility.Visible ? DialogInput.Text : "ok");
        }

        void DialogCancel_Click(object sender, RoutedEventArgs e) => CloseDialog(null);

        // ============================================================ actions

        void Projects_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (refreshing) return;
            var id = SelectedProjectId;
            if (id != null && !app.Store.IsFolder(id))
            {
                app.Store.Data.LastProjectId = id;
                app.Store.Data.LastTeamId = null;
            }
            RefreshEntries();
        }

        async void StartStop_Click(object sender, RoutedEventArgs e)
        {
            if (app.Store.Running != null)
            {
                app.StopTimer();
                return;
            }
            var next = app.Store.NextProject;
            if (next == null)
            {
                await AskAsync(Loc.T("NoSelectionTitle"), Loc.T("NoProjects"), null, Loc.T("OK"));
                return;
            }
            app.StartTimer(next.Id, next.TeamId);
        }

        void QuickStart_Click(object sender, RoutedEventArgs e)
        {
            var id = (sender as FrameworkElement)?.Tag as string;
            if (id == null) return;
            var running = app.Store.Running;
            if (running != null && running.ProjectId == id && running.TeamId == null) app.StopTimer();
            else app.StartTimer(id);
        }

        void TeamQuickStart_Click(object sender, RoutedEventArgs e)
        {
            if (!((sender as FrameworkElement)?.Tag is ChipRow chip) || chip.TeamId == null) return;
            var running = app.Store.Running;
            if (running != null && running.ProjectId == chip.Id && running.TeamId == chip.TeamId) app.StopTimer();
            else app.StartTimer(chip.Id, chip.TeamId);
        }

        void ManageTeam_Click(object sender, RoutedEventArgs e) => App.OpenUrl(SyncClient.SiteUrl + "/team");

        async void New_Click(object sender, RoutedEventArgs e)
        {
            // created in the selected folder, or in the folder of the selected project
            var sel = app.Store.Find(SelectedProjectId);
            string folderId = sel == null ? null : (sel.IsFolder ? sel.Id : sel.ParentId);
            var name = await AskAsync(Loc.T("NewProject"), null, "", Loc.T("Create"),
                color: Palette.Next(app.Store.Data.Projects), askParent: true, parentId: folderId, askRate: true);
            if (string.IsNullOrWhiteSpace(name)) return;
            var p = app.Store.AddProject(name.Trim(), dialogColor, false, dialogParent);
            app.Store.SetProjectRate(p.Id, dialogRateKind, dialogRate, dialogCurrency);
            app.Store.Data.LastProjectId = p.Id;
            app.Store.Data.LastTeamId = null;
            pendingSelect = p.Id;
            ProjectsList.SelectedItem = null;
            app.RefreshAll();
        }

        async void NewFolder_Click(object sender, RoutedEventArgs e)
        {
            var name = await AskAsync(Loc.T("NewFolder"), null, "", Loc.T("Create"),
                color: Palette.Next(app.Store.Data.Projects), askRate: true, rateForFolder: true);
            if (string.IsNullOrWhiteSpace(name)) return;
            var f = app.Store.AddProject(name.Trim(), dialogColor, true);
            app.Store.SetProjectRate(f.Id, dialogRateKind, dialogRate, dialogCurrency);
            pendingSelect = f.Id;
            ProjectsList.SelectedItem = null;
            app.RefreshAll();
        }

        async void Edit_Click(object sender, RoutedEventArgs e)
        {
            var p = app.Store.Find(SelectedProjectId);
            if (p == null) return;
            var name = await AskAsync(Loc.T(p.IsFolder ? "EditFolder" : "EditProject"), null, p.Name, Loc.T("Save"),
                color: p.Color ?? Palette.Colors[0], askParent: !p.IsFolder, parentId: p.ParentId,
                askRate: true, rateOf: p, rateForFolder: p.IsFolder);
            if (string.IsNullOrWhiteSpace(name)) return;
            app.Store.UpdateProject(p.Id, name.Trim(), dialogColor);
            if (!p.IsFolder) app.Store.MoveProject(p.Id, dialogParent);
            app.Store.SetProjectRate(p.Id, dialogRateKind, dialogRate, dialogCurrency);
            pendingSelect = p.Id;
            app.RefreshAll();
        }

        void MoveUp_Click(object sender, RoutedEventArgs e) => MoveSelected(-1);
        void MoveDown_Click(object sender, RoutedEventArgs e) => MoveSelected(+1);

        /// <summary>One place up or down among its siblings (folders move with their projects).</summary>
        void MoveSelected(int dir)
        {
            var id = SelectedProjectId;
            if (id == null || !app.Store.Reorder(id, dir)) return;
            pendingSelect = id;
            app.RefreshAll();
        }

        async void Delete_Click(object sender, RoutedEventArgs e)
        {
            var p = app.Store.Find(SelectedProjectId);
            if (p == null) return;
            var ok = await AskAsync(Loc.F("DeleteProjectTitle", p.Name),
                p.IsFolder
                    ? Loc.F("DeleteFolderMsg", app.Store.ChildrenOf(p.Id).Count)
                    : Loc.F("DeleteProjectMsg", app.Store.EntriesFor(p.Id).Count),
                null, Loc.T("Delete"), danger: true);
            if (ok == null) return;
            var running = app.Store.Running;
            if (running != null && running.ProjectId == p.Id) app.StopTimer();
            app.Store.DeleteProject(p.Id);
            ProjectsList.SelectedItem = null;
            app.RefreshAll();
        }

        // ------------------------------------------------------------ entry dialog (start, end, comment)

        string editEntryId;

        void EditEntry_Click(object sender, RoutedEventArgs e) => OpenEntryDialog((sender as FrameworkElement)?.Tag as string);

        /// <summary>Entry dialog (start, end, comment) of an entry: pencil in the lists, click in the calendar.</summary>
        void OpenEntryDialog(string id)
        {
            var entry = app.Store.FindEntry(id);
            if (entry == null) return;
            editEntryId = entry.Id;
            var team = app.Store.Team(entry.TeamId);
            EntryProjectText.Text = (team != null ? team.Name + " › " : "") + (app.Store.FullName(app.Store.ProjectOf(entry)) ?? "?");
            EntryStartDate.SelectedDate = entry.Start.Date;
            EntryStartTime.Text = entry.Start.ToString("HH:mm:ss");
            // a running timer keeps running unless "Stop the timer at" is ticked; its end is offered as now
            bool running = entry.End == null;
            var end = entry.End ?? DateTime.Now;
            EntryEndDate.SelectedDate = end.Date;
            EntryEndTime.Text = end.ToString("HH:mm:ss");
            EntryStopCheck.IsChecked = false;
            EntryStopCheck.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
            EntryEndLabel.Visibility = running ? Visibility.Collapsed : Visibility.Visible;
            EntryEndFields.Margin = new Thickness(0, running ? 8 : 0, 0, 0);
            EntryEndPanel.Visibility = running ? Visibility.Collapsed : Visibility.Visible;
            EntryNoteBox.Text = entry.Note ?? "";
            EntryErrorText.Visibility = Visibility.Collapsed;
            EntryOverlay.Visibility = Visibility.Visible;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                var focus = running ? (Control)EntryStopCheck : EntryEndTime;
                focus.Focus();
                if (focus is TextBox tb) tb.SelectAll();
            }), DispatcherPriority.Input);
        }

        void EntryStop_Changed(object sender, RoutedEventArgs e)
        {
            bool stop = EntryStopCheck.IsChecked == true;
            EntryEndPanel.Visibility = stop ? Visibility.Visible : Visibility.Collapsed;
            if (stop) { EntryEndTime.Focus(); EntryEndTime.SelectAll(); }
        }

        void EntryOverlay_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape) { e.Handled = true; CloseEntryDialog(); }
            // Enter saves, except in a date picker (it first takes the typed date) and on the check box
            else if (e.Key == Key.Enter && !(e.OriginalSource is CheckBox) && !InDatePicker(e.OriginalSource as DependencyObject))
            {
                e.Handled = true;
                SaveEntryDialog();
            }
        }

        static bool InDatePicker(DependencyObject d)
        {
            for (; d != null; d = VisualTreeHelper.GetParent(d))
                if (d is DatePicker) return true;
            return false;
        }

        void EntryCancel_Click(object sender, RoutedEventArgs e) => CloseEntryDialog();
        void EntrySave_Click(object sender, RoutedEventArgs e) => SaveEntryDialog();

        void CloseEntryDialog()
        {
            EntryOverlay.Visibility = Visibility.Collapsed;
            editEntryId = null;
        }

        void SaveEntryDialog()
        {
            var entry = app.Store.FindEntry(editEntryId);
            if (entry == null) { CloseEntryDialog(); return; } // deleted meanwhile (sync)
            bool keepRunning = entry.End == null && EntryStopCheck.IsChecked != true;
            var start = ReadDateTime(EntryStartDate, EntryStartTime);
            var end = keepRunning ? null : ReadDateTime(EntryEndDate, EntryEndTime);
            string error = start == null || (!keepRunning && end == null)
                ? Loc.T("EditBadTime")
                : app.Store.UpdateEntry(entry.Id, start.Value, end, EntryNoteBox.Text);
            if (error != null)
            {
                EntryErrorText.Text = error;
                EntryErrorText.Visibility = Visibility.Visible;
                return;
            }
            CloseEntryDialog();
            app.EntryEdited();
        }

        /// <summary>Date + "hh:mm:ss", seconds optional (also "14:30", "143015", "9h30", "9"). Null when invalid.</summary>
        static DateTime? ReadDateTime(DatePicker datePicker, TextBox timeBox)
        {
            var date = datePicker.SelectedDate;
            var m = Regex.Match(timeBox.Text.Trim(), @"^(\d{1,2})(?:[:.hH]?(\d{2})(?:[:.]?(\d{2}))?)?$");
            if (date == null || !m.Success) return null;
            int h = int.Parse(m.Groups[1].Value);
            int min = m.Groups[2].Success ? int.Parse(m.Groups[2].Value) : 0;
            int sec = m.Groups[3].Success ? int.Parse(m.Groups[3].Value) : 0;
            if (h > 23 || min > 59 || sec > 59) return null;
            return date.Value.Date.AddHours(h).AddMinutes(min).AddSeconds(sec);
        }

        async void DeleteEntry_Click(object sender, RoutedEventArgs e)
        {
            var id = (sender as FrameworkElement)?.Tag as string;
            var entry = app.Store.FindEntry(id);
            if (entry == null || !entry.End.HasValue) return;
            var ok = await AskAsync(Loc.T("DeleteEntryTitle"),
                string.Format(Loc.Culture, "{0:dddd dd MMMM, HH:mm:ss} → {1:HH:mm:ss} ({2})",
                    entry.Start, entry.End.Value, Fmt.Long(entry.End.Value - entry.Start)),
                null, Loc.T("Delete"), danger: true);
            if (ok == null) return;
            app.Store.DeleteEntry(id);
            app.RefreshAll();
        }
    }
}
