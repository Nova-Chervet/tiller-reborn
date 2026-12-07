using System;
using System.Collections.Generic;
using System.Linq;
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
        // Dial state machine: closed -> project ring -> settings menu -> value editor
        enum DialMode { Closed, Projects, SettingsMenu, EditValue }
        DialMode mode = DialMode.Closed;
        List<DialItem> dialItems = new List<DialItem>();
        int selIndex;
        string editKey;
        int editValue;

        const string SettingsId = "__settings__";
        const string RotationId = "__set_rotation__";
        const string MinEntryId = "__set_minentry__";
        const string OpenAppId = "__open_app__";
        const string CloseId = "__close__";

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
            dial.AutoHidden += () => mode = DialMode.Closed;

            // Notification area icon
            iconIdle = MakeIcon(Drawing.Color.FromArgb(150, 150, 160));
            iconRunning = MakeIcon(Drawing.Color.FromArgb(46, 204, 113));
            tray = new Forms.NotifyIcon { Icon = iconIdle, Text = "Tiller", Visible = true };
            tray.MouseClick += (s, a) => { if (a.Button == Forms.MouseButtons.Left) ShowMain(); };
            BuildTrayMenu();

            // Tiller
            device = new TillerDevice();
            device.SetStepsPerTurn(Store.Data.Settings.StepsPerTurn);
            device.Gesture += g => Dispatcher.BeginInvoke(new Action(() => OnGesture(g)));
            device.ConnectionChanged += c => Dispatcher.BeginInvoke(new Action(() => main.SetConnected(c)));
            device.SetLed(Store.Running != null); // a timer may have been running when the app was closed
            device.Start();

            tick = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            tick.Tick += (s, a) => Tick();
            tick.Start();

            RefreshAll();
            // started from "Start with Windows": stay in the notification area
            if (!e.Args.Contains("--minimized")) main.Show();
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

        void DialMessage(string title, string subtitle)
        {
            mode = DialMode.Closed;
            dial.ShowMessage(title, subtitle);
        }

        public void StartTimer(string projectId)
        {
            var p = Store.Find(projectId);
            if (p == null) return;
            if (Store.Running != null) Store.Stop();
            Store.Start(p.Id);
            device.SetLed(true);
            DialMessage("▶ " + p.Name, Loc.T("TimerStarted"));
            RefreshAll();
        }

        public void StopTimer()
        {
            var e = Store.Stop(out bool discarded);
            device.SetLed(false);
            if (e != null)
            {
                var p = Store.Find(e.ProjectId);
                DialMessage(p?.Name ?? Loc.T("Timer"), discarded
                    ? Loc.F("DiscardedFmt", Store.Data.Settings.MinEntrySeconds)
                    : Loc.F("StoppedFmt", Fmt.Long(e.End.Value - e.Start)));
            }
            RefreshAll();
        }

        public void RefreshAll()
        {
            main.RefreshData();
            main.UpdateTimer();
            UpdateTray();
        }

        /// <summary>Settings changed from the app window.</summary>
        public void UpdateSettings(int stepsPerTurn, int minEntrySeconds)
        {
            var st = Store.Data.Settings;
            st.StepsPerTurn = Math.Clamp(stepsPerTurn, AppSettings.MinStepsPerTurn, AppSettings.MaxStepsPerTurn);
            st.MinEntrySeconds = Math.Clamp(minEntrySeconds, 0, AppSettings.MaxMinEntrySeconds);
            Store.Save();
            device.SetStepsPerTurn(st.StepsPerTurn);
            main.RefreshSettings();
        }

        // ------------------------------------------------------------ Tiller dial

        List<DialItem> ProjectItems()
        {
            var items = new List<DialItem>();
            foreach (var p in Store.Data.Projects)
                items.Add(new DialItem { Id = p.Id, Name = p.Name, Brush = Ui.BrushOf(p.Color) });
            items.Add(new DialItem
            {
                Id = SettingsId, Name = "⚙  " + Loc.T("Settings"),
                Hint = Loc.T("TapToOpen"), Hollow = true, Counted = false
            });
            return items;
        }

        List<DialItem> SettingsItems() => new List<DialItem>
        {
            new DialItem { Id = RotationId, Name = Loc.T("SetRotation"), Hint = FormatSetting(RotationId, Store.Data.Settings.StepsPerTurn), Counted = false },
            new DialItem { Id = MinEntryId, Name = Loc.T("SetMinEntry"), Hint = FormatSetting(MinEntryId, Store.Data.Settings.MinEntrySeconds), Counted = false },
            new DialItem { Id = OpenAppId, Name = Loc.T("OpenApp"), Hint = Loc.T("TapToOpenApp"), Counted = false },
            new DialItem { Id = CloseId, Name = Loc.T("Close"), Hint = Loc.T("TapToClose"), Hollow = true, Counted = false },
        };

        static string FormatSetting(string key, int v)
        {
            if (key == RotationId) return Loc.F("PerTurnFmt", v);
            return v == 0 ? Loc.T("Off") : Loc.F("SecondsFmt", v);
        }

        static int AdjustSetting(string key, int v, int dir)
        {
            if (key == RotationId)
                return Math.Clamp(v + dir, AppSettings.MinStepsPerTurn, AppSettings.MaxStepsPerTurn);
            // minimum time: 1 s steps up to 10 s, then 5 s steps
            int step = dir > 0 ? (v < 10 ? 1 : 5) : (v <= 10 ? 1 : 5);
            return Math.Clamp(v + dir * step, 0, AppSettings.MaxMinEntrySeconds);
        }

        void ShowRing(double seconds = 3)
        {
            var r = Store.Running;
            dial.ShowSelection(dialItems, selIndex, r?.ProjectId,
                r != null ? DateTime.Now - r.Start : (TimeSpan?)null, seconds);
        }

        void ShowEditor()
        {
            bool rotation = editKey == RotationId;
            double fraction = rotation
                ? (double)(editValue - AppSettings.MinStepsPerTurn) / (AppSettings.MaxStepsPerTurn - AppSettings.MinStepsPerTurn)
                : (double)editValue / AppSettings.MaxMinEntrySeconds;
            dial.ShowValue(Loc.T(rotation ? "SetRotationTitle" : "SetMinEntryTitle"),
                FormatSetting(editKey, editValue), fraction, Loc.T("AdjustHint"));
        }

        void OnGesture(GestureKind g)
        {
            var running = Store.Running;
            int dir = g == GestureKind.RotateNext ? 1 : -1;

            if (g != GestureKind.Tap)
            {
                switch (mode)
                {
                    case DialMode.Closed:
                        // the first step opens the ring on the current project
                        dialItems = ProjectItems();
                        var current = running?.ProjectId ?? Store.Data.LastProjectId;
                        selIndex = Math.Max(0, dialItems.FindIndex(p => p.Id == current));
                        mode = DialMode.Projects;
                        ShowRing();
                        break;
                    case DialMode.Projects:
                    case DialMode.SettingsMenu:
                        selIndex = ((selIndex + dir) % dialItems.Count + dialItems.Count) % dialItems.Count;
                        ShowRing(mode == DialMode.SettingsMenu ? 8 : 3);
                        break;
                    case DialMode.EditValue:
                        editValue = AdjustSetting(editKey, editValue, dir);
                        ShowEditor();
                        break;
                }
                return;
            }

            // Tap
            switch (mode)
            {
                case DialMode.Projects:
                {
                    var item = dialItems[Math.Clamp(selIndex, 0, dialItems.Count - 1)];
                    if (item.Id == SettingsId)
                    {
                        dialItems = SettingsItems();
                        selIndex = 0;
                        mode = DialMode.SettingsMenu;
                        ShowRing(8);
                    }
                    else if (running != null && running.ProjectId == item.Id) StopTimer();
                    else StartTimer(item.Id);
                    break;
                }
                case DialMode.SettingsMenu:
                {
                    var item = dialItems[Math.Clamp(selIndex, 0, dialItems.Count - 1)];
                    if (item.Id == RotationId || item.Id == MinEntryId)
                    {
                        editKey = item.Id;
                        editValue = item.Id == RotationId
                            ? Store.Data.Settings.StepsPerTurn
                            : Store.Data.Settings.MinEntrySeconds;
                        mode = DialMode.EditValue;
                        ShowEditor();
                    }
                    else if (item.Id == OpenAppId)
                    {
                        mode = DialMode.Closed;
                        dial.HideNow();
                        ShowMain();
                    }
                    else
                    {
                        mode = DialMode.Closed;
                        dial.HideNow();
                    }
                    break;
                }
                case DialMode.EditValue:
                {
                    if (editKey == RotationId)
                    {
                        Store.Data.Settings.StepsPerTurn = editValue;
                        device.SetStepsPerTurn(editValue);
                    }
                    else
                    {
                        Store.Data.Settings.MinEntrySeconds = editValue;
                    }
                    Store.Save();
                    main.RefreshSettings();
                    DialMessage(Loc.T("Saved"), Loc.F("SavedFmt",
                        Loc.T(editKey == RotationId ? "SetRotation" : "SetMinEntry"),
                        FormatSetting(editKey, editValue)));
                    break;
                }
                default: // dial closed
                    if (running != null) StopTimer();
                    else if (Store.Data.Projects.Count == 0) DialMessage(Loc.T("NoProjectsDial"), Loc.T("CreateInApp"));
                    else StartTimer((Store.Find(Store.Data.LastProjectId) ?? Store.Data.Projects[0]).Id);
                    break;
            }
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
