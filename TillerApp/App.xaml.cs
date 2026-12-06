using System;
using System.Threading;
using System.Windows;
using System.Windows.Threading;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;

namespace TillerApp
{
    public partial class App : Application
    {
        public Store Store { get; private set; }
        public bool Quitting { get; private set; }

        Mutex singleInstance;
        TillerDevice device;
        MainWindow main;
        DialWindow dial;
        Forms.NotifyIcon tray;
        Forms.ToolStripItem stopItem;
        Drawing.Icon iconIdle, iconRunning;
        DispatcherTimer tick;
        int selIndex;

        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);

            Store = Store.Load();
            Loc.SetLanguage(Store.Data.Language);

            singleInstance = new Mutex(true, "TillerNova.SingleInstance", out bool created);
            if (!created)
            {
                MessageBox.Show(Loc.T("AlreadyRunning"), "Tiller");
                Shutdown();
                return;
            }

            if (Store.LoadError.HasValue)
                MessageBox.Show(Loc.F("LoadError", Store.LoadError.Value.Message, Store.LoadError.Value.Backup),
                    "Tiller", MessageBoxButton.OK, MessageBoxImage.Warning);

            Wpf.Ui.Appearance.ApplicationThemeManager.ApplySystemTheme(); // light/dark like Windows
            main = new MainWindow(this);
            dial = new DialWindow();

            // Notification area icon
            iconIdle = MakeIcon(Drawing.Color.FromArgb(150, 150, 160));
            iconRunning = MakeIcon(Drawing.Color.FromArgb(46, 204, 113));
            tray = new Forms.NotifyIcon { Icon = iconIdle, Text = "Tiller", Visible = true };
            tray.MouseClick += (s, a) => { if (a.Button == Forms.MouseButtons.Left) ShowMain(); };
            BuildTrayMenu();

            // Tiller
            device = new TillerDevice();
            device.Gesture += g => Dispatcher.BeginInvoke(new Action(() => OnGesture(g)));
            device.ConnectionChanged += c => Dispatcher.BeginInvoke(new Action(() => main.SetConnected(c)));
            device.SetLed(Store.Running != null); // a timer may have been running when the app was closed
            device.Start();

            tick = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            tick.Tick += (s, a) => Tick();
            tick.Start();

            RefreshAll();
            main.Show();
        }

        protected override void OnExit(ExitEventArgs e)
        {
            device?.Dispose();
            if (tray != null) { tray.Visible = false; tray.Dispose(); }
            base.OnExit(e);
        }

        void BuildTrayMenu()
        {
            var old = tray.ContextMenuStrip;
            var menu = new Forms.ContextMenuStrip();
            menu.Items.Add(Loc.T("TrayOpen"), null, (s, a) => ShowMain());
            stopItem = menu.Items.Add(Loc.T("TrayStop"), null, (s, a) => StopTimer());
            menu.Items.Add(new Forms.ToolStripSeparator());
            menu.Items.Add(Loc.T("TrayQuit"), null, (s, a) => Quit());
            stopItem.Enabled = Store.Running != null;
            tray.ContextMenuStrip = menu;
            old?.Dispose();
        }

        // ------------------------------------------------------------ actions

        public void SetLanguage(string lang)
        {
            if (lang == Store.Data.Language) return;
            Store.Data.Language = lang;
            Store.Save();
            Loc.SetLanguage(lang);
            BuildTrayMenu();
            main.OnLanguageChanged();
            RefreshAll();
        }

        public void StartTimer(string projectId)
        {
            var p = Store.Find(projectId);
            if (p == null) return;
            if (Store.Running != null) Store.Stop();
            Store.Start(p.Id);
            device.SetLed(true);
            dial.ShowMessage("▶ " + p.Name, Loc.T("TimerStarted"));
            RefreshAll();
        }

        public void StopTimer()
        {
            var e = Store.Stop();
            device.SetLed(false);
            if (e != null)
            {
                var p = Store.Find(e.ProjectId);
                dial.ShowMessage(p?.Name ?? Loc.T("Timer"), Loc.F("StoppedFmt", Fmt.Long(e.End.Value - e.Start)));
            }
            RefreshAll();
        }

        public void RefreshAll()
        {
            main.RefreshProjects();
            main.UpdateTimer();
            UpdateTray();
        }

        void OnGesture(GestureKind g)
        {
            var projects = Store.Data.Projects;
            if (projects.Count == 0)
            {
                dial.ShowMessage(Loc.T("NoProjectsDial"), Loc.T("CreateInApp"));
                return;
            }
            var running = Store.Running;

            if (g == GestureKind.Tap)
            {
                if (dial.IsSelecting)
                {
                    var p = projects[Math.Clamp(selIndex, 0, projects.Count - 1)];
                    if (running != null && running.ProjectId == p.Id) StopTimer();
                    else StartTimer(p.Id);
                }
                else if (running != null)
                {
                    StopTimer();
                }
                else
                {
                    var last = Store.Find(Store.Data.LastProjectId) ?? projects[0];
                    StartTimer(last.Id);
                }
                return;
            }

            // Rotation: the first step opens the dial on the current project, the next ones move it
            if (!dial.IsSelecting)
            {
                var current = running?.ProjectId ?? Store.Data.LastProjectId;
                selIndex = Math.Max(0, projects.FindIndex(p => p.Id == current));
            }
            else
            {
                int step = g == GestureKind.RotateNext ? 1 : -1;
                selIndex = ((selIndex + step) % projects.Count + projects.Count) % projects.Count;
            }
            dial.ShowSelection(projects, selIndex, running?.ProjectId,
                running != null ? DateTime.Now - running.Start : (TimeSpan?)null);
        }

        void Tick()
        {
            main.UpdateTimer();
            UpdateTray();
            var r = Store.Running;
            dial.UpdateLive(r?.ProjectId, r != null ? DateTime.Now - r.Start : (TimeSpan?)null);
        }

        void UpdateTray()
        {
            var r = Store.Running;
            tray.Icon = r != null ? iconRunning : iconIdle;
            stopItem.Enabled = r != null;
            string text = "Tiller";
            if (r != null) text = $"▶ {Store.Find(r.ProjectId)?.Name} {Fmt.Clock(DateTime.Now - r.Start)}";
            tray.Text = text.Length > 63 ? text.Substring(0, 63) : text;
        }

        void ShowMain()
        {
            main.Show();
            main.WindowState = WindowState.Normal;
            main.Activate();
        }

        void Quit()
        {
            Quitting = true;
            main.Close();
            Shutdown();
        }

        static Drawing.Icon MakeIcon(Drawing.Color center)
        {
            using (var bmp = new Drawing.Bitmap(32, 32))
            {
                using (var g = Drawing.Graphics.FromImage(bmp))
                using (var ring = new Drawing.SolidBrush(Drawing.Color.FromArgb(70, 70, 80)))
                using (var dot = new Drawing.SolidBrush(center))
                {
                    g.SmoothingMode = Drawing.Drawing2D.SmoothingMode.AntiAlias;
                    g.Clear(Drawing.Color.Transparent);
                    g.FillEllipse(ring, 1, 1, 30, 30);
                    g.FillEllipse(dot, 9, 9, 14, 14);
                }
                return Drawing.Icon.FromHandle(bmp.GetHicon());
            }
        }
    }
}
