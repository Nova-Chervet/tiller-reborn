using System;
using System.ComponentModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using UiControls = Wpf.Ui.Controls;

namespace TillerApp
{
    public class ProjectRow
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public string TotalText { get; set; }
        public Brush DotBrush { get; set; }
    }

    public class EntryRow
    {
        public string Id { get; set; }
        public string Date { get; set; }
        public string RangeText { get; set; }
        public string DurationText { get; set; }
        public Visibility DeleteVisibility { get; set; }
    }

    public partial class MainWindow : UiControls.FluentWindow
    {
        static readonly Brush GreenBrush = new SolidColorBrush(Color.FromRgb(46, 204, 113));
        static readonly Brush GreyBrush = new SolidColorBrush(Color.FromRgb(130, 130, 140));

        readonly App app;
        bool refreshing;
        bool connected;
        TaskCompletionSource<string> dialogTcs;

        public MainWindow(App app)
        {
            InitializeComponent();
            this.app = app;
            Wpf.Ui.Appearance.SystemThemeWatcher.Watch(this);
            SelectLanguageItem();
            SetConnected(false);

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

        // ------------------------------------------------------------ display

        public void SetConnected(bool isConnected)
        {
            connected = isConnected;
            StatusDot.Fill = connected ? GreenBrush : GreyBrush;
            StatusText.Text = Loc.T(connected ? "Connected" : "Disconnected");
        }

        public void OnLanguageChanged()
        {
            SetConnected(connected);
            SelectLanguageItem();
        }

        void SelectLanguageItem()
        {
            refreshing = true;
            foreach (ComboBoxItem item in LanguageBox.Items)
                if ((string)item.Tag == Loc.Lang) LanguageBox.SelectedItem = item;
            refreshing = false;
        }

        void Language_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (refreshing) return;
            if (LanguageBox.SelectedItem is ComboBoxItem item) app.SetLanguage((string)item.Tag);
        }

        public void RefreshProjects()
        {
            refreshing = true;
            var selected = SelectedProjectId ?? app.Store.Data.LastProjectId;
            var running = app.Store.Running;
            var rows = app.Store.Data.Projects.Select(p => new ProjectRow
            {
                Id = p.Id,
                Name = p.Name,
                TotalText = Fmt.Short(app.Store.TotalFor(p.Id)),
                DotBrush = running != null && running.ProjectId == p.Id ? GreenBrush : Brushes.Transparent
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

            var entries = app.Store.EntriesFor(p.Id);
            ProjectTitle.Text = p.Name;
            ProjectTotal.Text = entries.Count == 0
                ? Loc.T("NoEntriesShort")
                : Loc.F("TotalFmt", Fmt.Long(app.Store.TotalFor(p.Id)), entries.Count);
            NoEntriesText.Visibility = entries.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            EntriesList.ItemsSource = entries.Select(e => new EntryRow
            {
                Id = e.Id,
                Date = e.Start.ToString("ddd dd MMM yyyy", Loc.Culture),
                RangeText = e.Start.ToString("HH:mm") + "  →  " + (e.End.HasValue ? e.End.Value.ToString("HH:mm") : Loc.T("RunningShort")),
                DurationText = Fmt.Long((e.End ?? DateTime.Now) - e.Start),
                DeleteVisibility = e.End.HasValue ? Visibility.Visible : Visibility.Hidden
            }).ToList();
        }

        public void UpdateTimer()
        {
            var r = app.Store.Running;
            if (r == null)
            {
                TimerClock.Text = "00:00:00";
                TimerClock.Opacity = 0.35;
                TimerText.Text = Loc.T("NoTimer");
                StartStopButton.Content = Loc.T("Start");
                StartStopButton.Appearance = UiControls.ControlAppearance.Primary;
                StartStopButton.Icon = new UiControls.SymbolIcon { Symbol = UiControls.SymbolRegular.Play24 };
            }
            else
            {
                var p = app.Store.Find(r.ProjectId);
                TimerClock.Text = Fmt.Clock(DateTime.Now - r.Start);
                TimerClock.Opacity = 1;
                TimerText.Text = Loc.F("RunningFmt", p?.Name);
                StartStopButton.Content = Loc.T("Stop");
                StartStopButton.Appearance = UiControls.ControlAppearance.Danger;
                StartStopButton.Icon = new UiControls.SymbolIcon { Symbol = UiControls.SymbolRegular.Stop24 };
            }
        }

        // ------------------------------------------------------------ in-window dialog

        Task<string> AskAsync(string title, string message, string input, string primary, bool danger = false)
        {
            dialogTcs?.TrySetResult(null);
            DialogTitle.Text = title;
            DialogMessage.Text = message ?? "";
            DialogMessage.Visibility = string.IsNullOrEmpty(message) ? Visibility.Collapsed : Visibility.Visible;
            DialogInput.Visibility = input == null ? Visibility.Collapsed : Visibility.Visible;
            DialogInput.Text = input ?? "";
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

        void CloseDialog(string result)
        {
            DialogOverlay.Visibility = Visibility.Collapsed;
            var tcs = dialogTcs;
            dialogTcs = null;
            tcs?.TrySetResult(result);
        }

        void DialogPrimary_Click(object sender, RoutedEventArgs e) =>
            CloseDialog(DialogInput.Visibility == Visibility.Visible ? DialogInput.Text : "ok");

        void DialogCancel_Click(object sender, RoutedEventArgs e) => CloseDialog(null);

        // ------------------------------------------------------------ actions

        void Projects_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (refreshing) return;
            var id = SelectedProjectId;
            if (id != null) app.Store.Data.LastProjectId = id;
            RefreshEntries();
        }

        async void StartStop_Click(object sender, RoutedEventArgs e)
        {
            if (app.Store.Running != null)
            {
                app.StopTimer();
                return;
            }
            var id = SelectedProjectId;
            if (id == null)
            {
                await AskAsync(Loc.T("NoSelectionTitle"), Loc.T("NoSelectionMsg"), null, Loc.T("OK"));
                return;
            }
            app.StartTimer(id);
        }

        async void New_Click(object sender, RoutedEventArgs e)
        {
            var name = await AskAsync(Loc.T("NewProject"), null, "", Loc.T("Create"));
            if (string.IsNullOrWhiteSpace(name)) return;
            var p = app.Store.AddProject(name.Trim());
            app.Store.Data.LastProjectId = p.Id;
            ProjectsList.SelectedItem = null;
            app.RefreshAll();
        }

        async void Rename_Click(object sender, RoutedEventArgs e)
        {
            var p = app.Store.Find(SelectedProjectId);
            if (p == null) return;
            var name = await AskAsync(Loc.T("RenameProject"), null, p.Name, Loc.T("Rename"));
            if (string.IsNullOrWhiteSpace(name)) return;
            app.Store.Rename(p.Id, name.Trim());
            app.RefreshAll();
        }

        async void Delete_Click(object sender, RoutedEventArgs e)
        {
            var p = app.Store.Find(SelectedProjectId);
            if (p == null) return;
            int n = app.Store.EntriesFor(p.Id).Count;
            var ok = await AskAsync(Loc.F("DeleteProjectTitle", p.Name),
                Loc.F("DeleteProjectMsg", n), null, Loc.T("Delete"), danger: true);
            if (ok == null) return;
            var running = app.Store.Running;
            if (running != null && running.ProjectId == p.Id) app.StopTimer();
            app.Store.DeleteProject(p.Id);
            ProjectsList.SelectedItem = null;
            app.RefreshAll();
        }

        async void DeleteEntry_Click(object sender, RoutedEventArgs e)
        {
            var id = (sender as FrameworkElement)?.Tag as string;
            var entry = app.Store.Data.Entries.FirstOrDefault(x => x.Id == id);
            if (entry == null || !entry.End.HasValue) return;
            var ok = await AskAsync(Loc.T("DeleteEntryTitle"),
                string.Format(Loc.Culture, "{0:dddd dd MMMM, HH:mm} → {1:HH:mm} ({2})",
                    entry.Start, entry.End.Value, Fmt.Long(entry.End.Value - entry.Start)),
                null, Loc.T("Delete"), danger: true);
            if (ok == null) return;
            app.Store.DeleteEntry(id);
            app.RefreshAll();
        }
    }
}
