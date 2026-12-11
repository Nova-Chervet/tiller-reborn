using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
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
        /// <summary>Timeular cube, while enabled in the settings (null otherwise).</summary>
        TimeularDevice cube;
        /// <summary>Last face of the cube on top (0 = dock), null until read.</summary>
        int? cubeFace;
        /// <summary>Folder face the cube went through: the other faces run that folder's projects until the dock (null = first level).</summary>
        int? cubeFolderFace;
        /// <summary>A flip is acted on once the cube has rested on a face for a moment (not each face it rolls over).</summary>
        DispatcherTimer cubeSettle;
        int cubePendingFace;
        MainWindow main;
        DialWindow dial;
        /// <summary>Timer widget, shown while the main window is hidden (setting ShowWidget).</summary>
        WidgetWindow widget;
        bool widgetPlaced;
        Forms.NotifyIcon tray;
        Forms.ToolStripItem stopItem;
        Drawing.Icon iconIdle, iconRunning;
        DispatcherTimer tick;
        DispatcherTimer updateTimer;
        bool ownsMutex;
        string notifiedVersion;

        // sync
        DispatcherTimer syncSoon;   // a few seconds after a local change
        DispatcherTimer syncTimer;  // regularly, to get changes made on other computers
        bool syncAgain;
        public bool Syncing { get; private set; }
        // Automatic syncs wait until then after errors (server down, too many requests…): the app slows
        // down instead of calling every 20 s. "Sync now" ignores it.
        DateTime syncPausedUntil = DateTime.MinValue;
        int syncFailures;
        static readonly Random Jitter = new Random();
        /// <summary>Message about the last sync if it failed, else null.</summary>
        public string SyncError { get; private set; }
        /// <summary>Trial / subscription, from the server (null until known).</summary>
        public AccountInfo Account { get; private set; }

        public UpdateState UpdateState { get; private set; } = UpdateState.Idle;
        /// <summary>Newer release found on GitHub, or null.</summary>
        public UpdateInfo UpdateAvailable { get; private set; }
        public double UpdateProgress { get; private set; }
        public string UpdateError { get; private set; }
        // Dial state machine: closed -> project ring -> settings menu -> value editor;
        // a double tap on a project shows its insights
        enum DialMode { Closed, Projects, SettingsMenu, EditValue, Insights }
        DialMode mode = DialMode.Closed;
        List<DialItem> dialItems = new List<DialItem>();
        int selIndex;
        /// <summary>Folder whose projects are shown on the ring (null = top level).</summary>
        string dialFolderId;
        /// <summary>Team whose folders and projects are shown on the ring (null = personal).</summary>
        int? dialTeamId;
        /// <summary>The ring shows the list of teams (more than one team).</summary>
        bool dialTeamList;
        string editKey;
        int editValue;

        // Double tap: where a double tap means something, a tap waits a moment for a second one
        /// <summary>Extra time, on top of the tap duration, to make the second tap of a double tap.</summary>
        const int DoubleTapGapMs = 300;
        DispatcherTimer tapTimer;
        bool tapPending;
        DialMode tapMode;
        string insightsId;
        int? insightsTeamId;
        /// <summary>Where the insights were opened from (Projects or Closed).</summary>
        DialMode insightsFrom;

        const string SettingsId = "__settings__";
        const string RotationId = "__set_rotation__";
        const string MinEntryId = "__set_minentry__";
        const string GraceId = "__set_grace__";
        const string OpenAppId = "__open_app__";
        const string CloseId = "__close__";
        const string BackId = "__back__";
        /// <summary>"Team" entry of the top level; with several teams, one "__team:&lt;id&gt;" per team in the team list.</summary>
        const string TeamItemId = "__team__";
        const string TeamPrefix = "__team:";

        /// <summary>Unexpected errors: written to %APPDATA%\TillerNova\crash.log (with the version), and said, instead
        /// of the app vanishing without a trace.</summary>
        void LogCrashes()
        {
            DispatcherUnhandledException += (s, a) =>
            {
                WriteCrash(a.Exception);
                // once started, keep running: one failed action is not worth losing the app. During the start,
                // let it end (half started, it would stay in memory with no window and no tray icon).
                a.Handled = started;
                try
                {
                    MessageBox.Show("Tiller Reborn: " + a.Exception.Message + "\n\n" + Path.Combine(Store.Dir, "crash.log"),
                        "Tiller Reborn", MessageBoxButton.OK, MessageBoxImage.Error);
                }
                catch { }
            };
            AppDomain.CurrentDomain.UnhandledException += (s, a) => WriteCrash(a.ExceptionObject as Exception);
            TaskScheduler.UnobservedTaskException += (s, a) => { WriteCrash(a.Exception); a.SetObserved(); };
        }

        /// <summary>Set at the end of OnStartup.</summary>
        bool started;

        static void WriteCrash(Exception ex)
        {
            try
            {
                Directory.CreateDirectory(Store.Dir);
                var file = Path.Combine(Store.Dir, "crash.log");
                if (File.Exists(file) && new FileInfo(file).Length > 1_000_000) File.Delete(file); // never grows forever
                File.AppendAllText(file, $"==== {DateTime.Now:yyyy-MM-dd HH:mm:ss} · version {Updater.Current} · {Environment.ProcessPath}\n{ex}\n\n");
            }
            catch { }
        }

        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);
            LogCrashes();

            Store = Store.Load();
            Loc.SetLanguage(Store.Data.Language);

            // After an update, the new exe waits for the old instance to exit
            singleInstance = new Mutex(false, "TillerNova.SingleInstance");
            try { ownsMutex = singleInstance.WaitOne(e.Args.Contains(Updater.AfterUpdateArg) ? 20000 : 0); }
            catch (AbandonedMutexException) { ownsMutex = true; } // previous instance exited without releasing it
            if (!ownsMutex)
            {
                MessageBox.Show(Loc.T("AlreadyRunning"), "Tiller Reborn");
                Shutdown();
                return;
            }

            // a stable file name ("Tiller Reborn.exe") instead of the version it was downloaded as;
            // "start with Windows" then points to it
            Updater.EnsureStableName();
            try { if (StartupHelper.IsEnabled()) StartupHelper.Set(true); } catch { }

            if (Store.LoadError.HasValue)
                MessageBox.Show(Loc.F("LoadError", Store.LoadError.Value.Message, Store.LoadError.Value.Backup),
                    "Tiller Reborn", MessageBoxButton.OK, MessageBoxImage.Warning);

            main = new MainWindow(this);
            ApplyTheme(); // dark by default, light, or like Windows
            dial = new DialWindow();
            dial.AutoHidden += () => mode = DialMode.Closed;
            widget = new WidgetWindow();
            widget.OpenRequested += ShowMain;
            widget.StopRequested += StopTimer;
            widget.HideRequested += () => SetShowWidget(false);
            widget.Moved += (x, y) =>
            {
                Store.Data.Settings.WidgetLeft = x;
                Store.Data.Settings.WidgetTop = y;
                Store.Save();
            };
            main.IsVisibleChanged += (s, a) => UpdateWidget(); // minimised / closed to the tray, or opened again
            tapTimer = new DispatcherTimer();
            tapTimer.Tick += (s, a) => FlushPendingTap();

            // Notification area icon
            iconIdle = LoadIcon("TillerReborn.ico");
            iconRunning = LoadIcon("TillerRebornRunning.ico"); // green LED while a timer runs
            tray = new Forms.NotifyIcon { Icon = iconIdle, Text = "Tiller Reborn", Visible = true };
            tray.MouseClick += (s, a) => { if (a.Button == Forms.MouseButtons.Left) ShowMain(); };
            tray.BalloonTipClicked += (s, a) => ShowSettings();
            BuildTrayMenu();

            // Tiller
            device = new TillerDevice();
            device.SetStepsPerTurn(Store.Data.Settings.StepsPerTurn);
            device.SetTapMinMs(Store.Data.Settings.TapMinMs);
            device.Gesture += g => Dispatcher.BeginInvoke(new Action(() => OnGesture(g)));
            device.ConnectionChanged += c => Dispatcher.BeginInvoke(new Action(() => main.SetConnected(c)));
            device.SetLed(Store.Running != null); // a timer may have been running when the app was closed
            device.Start();

            // Timeular cube (optional)
            cubeSettle = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(800) };
            cubeSettle.Tick += (s, a) => { cubeSettle.Stop(); ApplyCubeFace(cubePendingFace); };
            StartCube();

            tick = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            tick.Tick += (s, a) => Tick();
            tick.Start();
            StartAwayWatch(); // away detection (App.Away.cs)

            // Updates: first check shortly after startup, then every 6 hours
            var firstCheck = new DispatcherTimer { Interval = TimeSpan.FromSeconds(15) };
            firstCheck.Tick += (s, a) =>
            {
                firstCheck.Stop();
                Updater.CleanUp(); // the previous exe is gone by now
                CheckForUpdates(false);
            };
            firstCheck.Start();
            updateTimer = new DispatcherTimer { Interval = TimeSpan.FromHours(6) };
            updateTimer.Tick += (s, a) => CheckForUpdates(false);
            updateTimer.Start();

            // Sync (only when signed in): shortly after each change, every 20 seconds to get the
            // changes made elsewhere (web, other PC), and when the window comes to the front
            syncSoon = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            syncSoon.Tick += (s, a) => { syncSoon.Stop(); SyncIfDue(); };
            syncTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(20) };
            syncTimer.Tick += (s, a) => SyncIfDue();
            syncTimer.Start();
            main.Activated += (s, a) => SyncIfDue();
            Store.DataChanged += ScheduleSync;
            if (Store.Data.Sync.SignedIn) syncSoon.Start();

            RefreshAll();
            // started from "Start with Windows": stay in the notification area
            if (!e.Args.Contains("--minimized")) main.Show();
            started = true;
        }

        protected override void OnExit(ExitEventArgs e)
        {
            StopAwayWatch();
            device?.Dispose();
            cube?.Dispose();
            if (tray != null) { tray.Visible = false; tray.Dispose(); }
            if (ownsMutex) { try { singleInstance.ReleaseMutex(); } catch { } }
            base.OnExit(e);
        }

        void BuildTrayMenu()
        {
            var old = tray.ContextMenuStrip;
            var menu = new Forms.ContextMenuStrip();
            menu.Items.Add(Loc.T("TrayOpen"), null, (s, a) => ShowMain());
            if (UpdateAvailable != null)
                menu.Items.Add(Loc.F("TrayUpdateFmt", UpdateAvailable.Version.ToString(3)), null, (s, a) => ShowSettings());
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

        /// <summary>Starts a timer on a project (teamId: a team project), stopping the running one.</summary>
        public void StartTimer(string projectId, int? teamId = null)
        {
            var p = Store.FindIn(teamId, projectId);
            if (p == null || p.IsFolder) return;
            if (!Store.CanTrackIn(teamId))
            {
                DialMessage(Store.Team(teamId)?.Name ?? Loc.T("Team"), Loc.T("TeamReadOnly"));
                return;
            }
            if (Store.Running != null) Store.Stop();
            var e = teamId == null ? Store.Start(p.Id) : Store.StartTeam(teamId.Value, p.Id);
            device.SetLed(true);
            DialMessage("▶ " + p.Name, e != null && Store.LastStartResumed
                ? Loc.F("TimerResumedFmt", Fmt.Long(DateTime.Now - e.Start))
                : Loc.T("TimerStarted"));
            RefreshAll();
        }

        public void StopTimer()
        {
            var e = Store.Stop(out bool discarded);
            device.SetLed(false);
            if (e != null)
            {
                var p = Store.ProjectOf(e);
                DialMessage(p?.Name ?? Loc.T("Timer"), discarded
                    ? Loc.F("DiscardedFmt", Store.Data.Settings.MinEntrySeconds)
                    : Loc.F("StoppedFmt", Fmt.Long(e.End.Value - e.Start)));
            }
            RefreshAll();
        }

        /// <summary>After an entry was edited in the window: a running timer may have been stopped there.</summary>
        public void EntryEdited()
        {
            device.SetLed(Store.Running != null);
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
            bool minEntryChanged = Store.SetMinEntrySeconds(minEntrySeconds);
            Store.Save();
            if (minEntryChanged) ScheduleSync(); // the website uses the same value
            device.SetStepsPerTurn(st.StepsPerTurn);
            main.RefreshSettings();
        }

        /// <summary>Away detection delay chosen in the settings (synced with the account).</summary>
        public void SetIdleMinutes(int minutes)
        {
            if (Store.SetIdleMinutes(minutes)) ScheduleSync();
            main.RefreshSettings();
        }

        /// <summary>Colour theme chosen in the settings (this PC only, not synced).</summary>
        public void SetTheme(string theme)
        {
            if (!AppSettings.Themes.Contains(theme) || theme == Store.Data.Settings.Theme) return;
            Store.Data.Settings.Theme = theme;
            Store.Save();
            ApplyTheme();
            main.RefreshSettings();
        }

        /// <summary>Is the main window following the Windows theme (SystemThemeWatcher)?</summary>
        bool themeWatched;

        /// <summary>Applies Settings.Theme: dark, light, or the Windows theme (followed while it changes).
        /// WPF-UI refuses to stop watching a window that is not loaded yet (it starts in the notification area):
        /// the watching changes once it is.</summary>
        void ApplyTheme()
        {
            var setting = Store.Data.Settings.Theme;
            if (setting == "system") Wpf.Ui.Appearance.ApplicationThemeManager.ApplySystemTheme();
            else
                Wpf.Ui.Appearance.ApplicationThemeManager.Apply(setting == "light"
                    ? Wpf.Ui.Appearance.ApplicationTheme.Light
                    : Wpf.Ui.Appearance.ApplicationTheme.Dark);

            bool watch = setting == "system";
            if (watch != themeWatched)
            {
                if (main.IsLoaded) SetThemeWatch(watch);
                else
                {
                    main.Loaded -= OnMainLoadedTheme; // once, even if the theme changes again before
                    main.Loaded += OnMainLoadedTheme;
                }
            }
            // the Mica backdrop of the window follows the theme (once loaded, it is drawn with the current one)
            if (main.IsLoaded)
                Wpf.Ui.Appearance.WindowBackgroundManager.UpdateBackground(main,
                    Wpf.Ui.Appearance.ApplicationThemeManager.GetAppTheme(), Wpf.Ui.Controls.WindowBackdropType.Mica);
        }

        void OnMainLoadedTheme(object sender, RoutedEventArgs e)
        {
            main.Loaded -= OnMainLoadedTheme;
            SetThemeWatch(Store.Data.Settings.Theme == "system");
        }

        void SetThemeWatch(bool watch)
        {
            if (watch == themeWatched) return;
            if (watch) Wpf.Ui.Appearance.SystemThemeWatcher.Watch(main);
            else Wpf.Ui.Appearance.SystemThemeWatcher.UnWatch(main);
            themeWatched = watch;
        }

        /// <summary>Default currency of the hourly rates, changed from the app window (synced: DataChanged schedules it).</summary>
        public void SetCurrency(string code)
        {
            if (Store.SetCurrency(code)) RefreshAll();
        }

        /// <summary>Show / hide the amounts everywhere (synced).</summary>
        public void SetHideAmounts(bool hide)
        {
            if (Store.SetHideAmounts(hide)) RefreshAll();
        }

        /// <summary>Grace delay changed from the app window (this PC only, not synced).</summary>
        public void SetGraceSeconds(int seconds)
        {
            if (!Store.SetGraceSeconds(seconds)) return;
            Store.Save();
            main.RefreshSettings();
        }

        /// <summary>Tap sensitivity changed from the app window.</summary>
        public void SetTapMinMs(int ms)
        {
            var st = Store.Data.Settings;
            st.TapMinMs = Math.Clamp(ms, AppSettings.MinTapMs, AppSettings.MaxTapMs);
            Store.Save();
            device.SetTapMinMs(st.TapMinMs);
            main.RefreshSettings();
        }

        // ------------------------------------------------------------ Timeular cube

        /// <summary>Face of the cube on top (0 = dock), null when unknown or the cube is off.</summary>
        public int? CubeTopFace => cube == null ? null : cubeFace;
        /// <summary>Folder face the cube is in (null = first level).</summary>
        public int? CubeFolderFace => cube == null ? null : cubeFolderFace;

        void StartCube()
        {
            var st = Store.Data.Settings;
            if (cube != null || !st.TimeularEnabled) return;
            cubeFace = null;
            cubeFolderFace = null;
            var dev = new TimeularDevice(st.TimeularAddress);
            cube = dev;
            // events still queued from a cube switched off meanwhile are dropped (cube != dev)
            dev.AddressFound += a => Dispatcher.BeginInvoke(new Action(() =>
            {
                if (cube != dev) return;
                Store.Data.Settings.TimeularAddress = a;
                Store.Save();
            }));
            dev.ConnectionChanged += c => Dispatcher.BeginInvoke(new Action(() => { if (cube == dev) main.SetCubeConnected(c); }));
            dev.FaceChanged += (f, fromConnect) => Dispatcher.BeginInvoke(new Action(() => { if (cube == dev) OnCubeFace(f); }));
            main.SetCubeConnected(false);
            dev.Start();
        }

        void StopCube()
        {
            cubeSettle?.Stop();
            cube?.Dispose();
            cube = null;
            cubeFace = null;
            cubeFolderFace = null;
            main.SetCubeConnected(null);
        }

        /// <summary>Cube switched on / off in the settings (this PC only).</summary>
        public void SetCubeEnabled(bool on)
        {
            var st = Store.Data.Settings;
            if (st.TimeularEnabled == on) return;
            st.TimeularEnabled = on;
            Store.Save();
            if (on) StartCube(); else StopCube();
            main.RefreshSettings();
        }

        /// <summary>Forgets the remembered cube: the next one found by its name is used (another cube, a new battery…).</summary>
        public void ForgetCube()
        {
            Store.Data.Settings.TimeularAddress = null;
            Store.Save();
            StopCube();
            StartCube();
            main.RefreshSettings();
        }

        /// <summary>Project of a face, chosen in the settings (projectId null: no project).</summary>
        public void SetCubeFace(int face, string projectId, int? teamId)
        {
            var faces = Store.Data.Settings.TimeularFaces;
            var old = faces.FirstOrDefault(f => f.Face == face);
            faces.RemoveAll(f => f.Face == face);
            if (projectId != null)
                faces.Add(new CubeFace
                {
                    Face = face, ProjectId = projectId, TeamId = teamId,
                    // the same folder chosen again keeps its faces
                    Inside = old != null && old.ProjectId == projectId && old.TeamId == teamId ? old.Inside : null,
                });
            if (cubeFolderFace == face) cubeFolderFace = null;
            Store.Save();
        }

        /// <summary>Project of a face while in the folder of folderFace (projectId null: no project).</summary>
        public void SetCubeFolderFace(int folderFace, int face, string projectId, int? teamId)
        {
            var folder = Store.Data.Settings.TimeularFaces.FirstOrDefault(f => f.Face == folderFace);
            if (folder == null || face == folderFace) return;
            folder.Inside ??= new List<CubeFace>();
            folder.Inside.RemoveAll(f => f.Face == face);
            if (projectId != null) folder.Inside.Add(new CubeFace { Face = face, ProjectId = projectId, TeamId = teamId });
            Store.Save();
        }

        /// <summary>The folder of a face mapping, or null if it is not (or no longer) a folder.</summary>
        Project CubeFolderOf(CubeFace map)
        {
            var p = map == null ? null : Store.FindIn(map.TeamId, map.ProjectId);
            return p != null && p.IsFolder ? p : null;
        }

        /// <summary>A face read from the cube: on a flip, or when (re)connecting. The first reading after the start
        /// only learns where the cube lies (it does not start a timer by itself); a reading equal to the last one
        /// (reconnection) changes nothing; a different one acts, even after a gap (the cube was flipped meanwhile).</summary>
        void OnCubeFace(int face)
        {
            if (cube == null || face < 0 || face > 8) return;
            bool first = cubeFace == null, same = cubeFace == face;
            cubeFace = face;
            main.CubeFaceChanged();
            if (first || same) return;
            if (main.CubeSetupActive) return; // assigning the faces in the settings: flips only show which face is up
            cubePendingFace = face;
            cubeSettle.Stop();
            cubeSettle.Start();
        }

        void ApplyCubeFace(int face)
        {
            if (cube == null || face != cubeFace) return;
            var running = Store.Running;
            var faces = Store.Data.Settings.TimeularFaces;
            if (face == 0)
            {
                cubeFolderFace = null; // the dock goes back to the first level
                main.CubeFaceChanged();
                if (running != null) StopTimer(); // and pauses
                return;
            }

            // in a folder: the other faces run its projects
            var folderMap = cubeFolderFace == null ? null : faces.FirstOrDefault(f => f.Face == cubeFolderFace);
            var folder = CubeFolderOf(folderMap);
            if (cubeFolderFace != null && folder == null) cubeFolderFace = null; // folder gone meanwhile
            if (folder != null)
            {
                if (face == cubeFolderFace) { ShowCubeFolder(folder); return; } // back on the folder face: nothing changes
                var inner = folderMap.Inside?.FirstOrDefault(f => f.Face == face);
                var ip = inner == null ? null : Store.FindIn(inner.TeamId, inner.ProjectId);
                if (ip == null || ip.IsFolder)
                {
                    if (running != null) StopTimer();
                    DialMessage(Loc.F("CubeFaceFmt", face), Loc.F("CubeUnassignedInFmt", folder.Name));
                    return;
                }
                if (running != null && running.ProjectId == ip.Id && running.TeamId == inner.TeamId) return;
                StartTimer(ip.Id, inner.TeamId);
                return;
            }

            var map = faces.FirstOrDefault(f => f.Face == face);
            var p = map == null ? null : Store.FindIn(map.TeamId, map.ProjectId);
            if (p != null && p.IsFolder)
            {
                // a folder face: enter it, the running timer goes on until a project of the folder is chosen
                cubeFolderFace = face;
                main.CubeFaceChanged();
                ShowCubeFolder(p);
                return;
            }
            if (p == null)
            {
                // a face without a project: what runs no longer matches the cube
                if (running != null) StopTimer();
                DialMessage(Loc.F("CubeFaceFmt", face), Loc.T("CubeUnassigned"));
                return;
            }
            if (running != null && running.ProjectId == p.Id && running.TeamId == map.TeamId) return;
            StartTimer(p.Id, map.TeamId);
        }

        void ShowCubeFolder(Project folder) => DialMessage("📁 " + folder.Name, Loc.T("CubeFolderHint"));

        // ------------------------------------------------------------ Tiller dial

        /// <summary>Top level of the ring: projects and folders, then Settings.</summary>
        List<DialItem> RootItems()
        {
            var items = new List<DialItem>();
            foreach (var p in Store.TopLevel)
                items.Add(p.IsFolder
                    ? new DialItem
                    {
                        Id = p.Id, Name = p.Name, Brush = Ui.BrushOf(p.Color), Folder = true,
                        Hint = Loc.F("FolderHintFmt", Store.ChildrenOf(p.Id).Count)
                    }
                    : new DialItem { Id = p.Id, Name = p.Name, Brush = Ui.BrushOf(p.Color) });
            // teams: one entry, so that team and personal projects never mix
            if (Store.Teams.Count > 0)
                items.Add(new DialItem
                {
                    Id = TeamItemId, Name = Store.Teams.Count == 1 ? Store.Teams[0].Name : Loc.T("Team"), Folder = true,
                    Brush = Ui.BrushOf(Palette.Colors[1]),
                    Hint = Store.Teams.Count == 1 ? TeamHint(Store.Teams[0]) : Loc.F("TeamsHintFmt", Store.Teams.Count),
                });
            items.Add(new DialItem
            {
                Id = SettingsId, Name = "⚙  " + Loc.T("Settings"),
                Hint = Loc.T("TapToOpen"), Hollow = true, Counted = false
            });
            return items;
        }

        string TeamHint(TeamSpace t) =>
            t.ReadOnly ? Loc.T("TeamReadOnlyShort") : Loc.F("TeamHintFmt", Store.TeamTrackable(t).Count());

        /// <summary>Several teams: one entry per team, then Back.</summary>
        List<DialItem> TeamListItems()
        {
            var items = Store.Teams.Select(t => new DialItem
            {
                Id = TeamPrefix + t.Id, Name = t.Name, Folder = true, Brush = Ui.BrushOf(Palette.Colors[1]), Hint = TeamHint(t),
            }).ToList();
            items.Add(new DialItem
            {
                Id = BackId, Name = "↩  " + Loc.T("Back"),
                Hint = Loc.T("TapToGoBack"), Hollow = true, Counted = false
            });
            return items;
        }

        /// <summary>Top level of a team: its folders and projects, then Back.</summary>
        List<DialItem> TeamRootItems(TeamSpace t)
        {
            var items = new List<DialItem>();
            foreach (var p in t == null ? new List<Project>() : Store.TeamTopLevel(t))
                items.Add(p.IsFolder
                    ? new DialItem
                    {
                        Id = p.Id, Name = p.Name, Brush = Ui.BrushOf(p.Color), Folder = true,
                        Hint = Loc.F("FolderHintFmt", Store.ChildrenIn(t.Id, p.Id).Count)
                    }
                    : new DialItem { Id = p.Id, Name = p.Name, Brush = Ui.BrushOf(p.Color) });
            items.Add(new DialItem
            {
                Id = BackId, Name = "↩  " + Loc.T("Back"),
                Hint = Loc.T("TapToGoBack"), Hollow = true, Counted = false
            });
            return items;
        }

        /// <summary>Inside a folder: its projects, then Back.</summary>
        List<DialItem> FolderItems(string folderId)
        {
            var items = new List<DialItem>();
            foreach (var p in Store.ChildrenIn(dialTeamId, folderId))
                items.Add(new DialItem { Id = p.Id, Name = p.Name, Brush = Ui.BrushOf(p.Color) });
            items.Add(new DialItem
            {
                Id = BackId, Name = "↩  " + Loc.T("Back"),
                Hint = Loc.T("TapToGoBack"), Hollow = true, Counted = false
            });
            return items;
        }

        /// <summary>Shows the project ring of a folder (null = top level) of a space (teamId null = personal),
        /// or the list of teams, on the item selectId if present.</summary>
        void OpenRing(string folderId, string selectId, int? teamId = null, bool teamList = false)
        {
            if (teamId != null && Store.Team(teamId) == null) { teamId = null; folderId = null; } // team gone (sync)
            dialTeamId = teamList ? null : teamId;
            dialTeamList = teamList && Store.Teams.Count > 1;
            dialFolderId = dialTeamList ? null : folderId;
            dialItems = dialTeamList ? TeamListItems()
                : dialFolderId != null ? FolderItems(dialFolderId)
                : dialTeamId != null ? TeamRootItems(Store.Team(dialTeamId))
                : RootItems();
            selIndex = Math.Max(0, dialItems.FindIndex(i => i.Id == selectId));
            mode = DialMode.Projects;
            ShowRing();
        }

        /// <summary>Opens a team: its top level, or the list of teams when there are several.</summary>
        void OpenTeam(string selectId = null)
        {
            if (Store.Teams.Count > 1) OpenRing(null, selectId, null, true);
            else if (Store.Teams.Count == 1) OpenTeamRoot(Store.Teams[0], selectId);
        }

        void OpenTeamRoot(TeamSpace t, string selectId = null)
        {
            if (!Store.TeamTopLevel(t).Any())
            {
                DialMessage(t.Name, Loc.T("NoTeamProjects"));
                return;
            }
            var current = Store.ProjectOf(Store.Running);
            if (selectId == null && current?.TeamId == t.Id) selectId = current.ParentId ?? current.Id;
            OpenRing(null, selectId, t.Id);
        }

        /// <summary>Item to mark as running on the ring: at a top level, the folder (or team) of the running project.</summary>
        string DialRunningId()
        {
            var r = Store.Running;
            if (r == null) return null;
            if (dialTeamList) return r.TeamId == null ? null : TeamPrefix + r.TeamId;
            if (dialTeamId != r.TeamId) return dialTeamId == null && dialFolderId == null ? TeamItemId : null;
            if (dialFolderId != null) return r.ProjectId;
            return Store.ProjectOf(r)?.ParentId ?? r.ProjectId;
        }

        /// <summary>Title in the middle of the ring: the folder, the team, or nothing at the personal top level.</summary>
        string RingTitle()
        {
            if (mode != DialMode.Projects) return null;
            if (dialTeamList) return Loc.T("Team");
            if (dialFolderId != null) return Store.FindIn(dialTeamId, dialFolderId)?.Name;
            return Store.Team(dialTeamId)?.Name;
        }

        List<DialItem> SettingsItems() => new List<DialItem>
        {
            new DialItem { Id = RotationId, Name = Loc.T("SetRotation"), Hint = FormatSetting(RotationId, Store.Data.Settings.StepsPerTurn), Counted = false },
            new DialItem { Id = MinEntryId, Name = Loc.T("SetMinEntry"), Hint = FormatSetting(MinEntryId, Store.Data.Settings.MinEntrySeconds), Counted = false },
            new DialItem { Id = GraceId, Name = Loc.T("SetGrace"), Hint = FormatSetting(GraceId, Store.Data.Settings.GraceSeconds), Counted = false },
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
            // minimum time, grace delay: 1 s steps up to 10 s, then 5 s steps
            int step = dir > 0 ? (v < 10 ? 1 : 5) : (v <= 10 ? 1 : 5);
            int max = key == GraceId ? AppSettings.MaxGraceSeconds : AppSettings.MaxMinEntrySeconds;
            return Math.Clamp(v + dir * step, 0, max);
        }

        void ShowRing(double seconds = 3)
        {
            var r = Store.Running;
            string title = RingTitle();
            dial.ShowSelection(dialItems, selIndex, DialRunningId(),
                r != null ? DateTime.Now - r.Start : (TimeSpan?)null, seconds, title);
        }

        void ShowEditor()
        {
            bool rotation = editKey == RotationId, grace = editKey == GraceId;
            double fraction = rotation
                ? (double)(editValue - AppSettings.MinStepsPerTurn) / (AppSettings.MaxStepsPerTurn - AppSettings.MinStepsPerTurn)
                : (double)editValue / (grace ? AppSettings.MaxGraceSeconds : AppSettings.MaxMinEntrySeconds);
            dial.ShowValue(Loc.T(rotation ? "SetRotationTitle" : grace ? "SetGraceTitle" : "SetMinEntryTitle"),
                FormatSetting(editKey, editValue), fraction, Loc.T("AdjustHint"));
        }

        void OnGesture(GestureKind g)
        {
            if (g != GestureKind.Tap)
            {
                FlushPendingTap(); // a turn right after a tap: the tap counts as a single tap
                HandleGesture(g);
                return;
            }

            if (tapPending)
            {
                // second tap in time: quick insights on the item of the first tap
                tapTimer.Stop();
                tapPending = false;
                ShowInsights(insightsId, tapMode);
                return;
            }

            insightsId = DoubleTapTarget();
            if (insightsId == null)
            {
                HandleGesture(g); // a double tap means nothing here: no waiting
                return;
            }
            tapPending = true;
            tapMode = mode;
            tapTimer.Interval = TimeSpan.FromMilliseconds(Store.Data.Settings.TapMinMs + DoubleTapGapMs);
            tapTimer.Start();
        }

        /// <summary>No second tap came (or the Tiller was turned): runs the waiting tap as a single tap.</summary>
        void FlushPendingTap()
        {
            if (!tapPending) return;
            tapTimer.Stop();
            tapPending = false;
            mode = tapMode; // the dial may have hidden itself while waiting
            HandleGesture(GestureKind.Tap);
        }

        /// <summary>Project or folder whose insights a double tap would show here, or null.</summary>
        string DoubleTapTarget()
        {
            if (mode == DialMode.Projects)
            {
                var item = dialItems[Math.Clamp(selIndex, 0, dialItems.Count - 1)];
                insightsTeamId = dialTeamId;
                return item.Id == SettingsId || item.Id == BackId || item.Id == TeamItemId || item.Id.StartsWith(TeamPrefix)
                    ? null : item.Id;
            }
            if (mode == DialMode.Closed)
            {
                // same project as a single tap: the running one, else the next one
                var p = Store.ProjectOf(Store.Running) ?? Store.NextProject;
                insightsTeamId = p?.TeamId;
                return p?.Id;
            }
            return null;
        }

        /// <summary>Today and this week for a project (or a folder and its projects), on the dial.</summary>
        void ShowInsights(string id, DialMode from)
        {
            var team = insightsTeamId;
            var p = Store.FindIn(team, id);
            if (p == null) return;
            var ids = new HashSet<string> { p.Id };
            if (p.IsFolder) foreach (var c in Store.ChildrenIn(team, p.Id)) ids.Add(c.Id);
            bool Of(TimeEntry e) => e.TeamId == team && ids.Contains(e.ProjectId);
            var all = Store.AllMine.ToList(); // "all" = all my time, personal and team

            var now = DateTime.Now;
            var weekStart = Stats.StartOfWeek(now);
            var d = new DialInsights
            {
                Name = p.Name,
                Brush = Ui.BrushOf(p.Color),
                Day = now.Date,
                TodayIndex = Stats.WeekdayIndex(now),
            };
            foreach (var c in Stats.Split(all, weekStart, weekStart.AddDays(7), now))
            {
                int k = (c.Day - weekStart).Days;
                if (k < 0 || k > 6) continue;
                d.DayAll[k] += c.Seconds;
            }
            foreach (var c in Stats.Split(all.Where(Of), weekStart, weekStart.AddDays(7), now))
            {
                int k = (c.Day - weekStart).Days;
                if (k >= 0 && k <= 6) d.DayMine[k] += c.Seconds;
            }
            d.TodayAll = d.DayAll[d.TodayIndex];
            d.TodayMine = d.DayMine[d.TodayIndex];
            d.WeekAll = d.DayAll.Sum();
            d.WeekMine = d.DayMine.Sum();
            foreach (var e in all)
            {
                var start = e.Start > d.Day ? e.Start : d.Day;
                var end = e.End ?? now;
                if (end > d.Day.AddDays(1)) end = d.Day.AddDays(1);
                if (end > start) d.Segments.Add((start, end, Of(e)));
            }
            if (Store.ShowAmounts)
            {
                string Value(DateTime a, DateTime b)
                {
                    var text = Money.Format(Store.ValueIn(a, b, now, Of, all), true);
                    return text.Length == 0 ? null : text;
                }
                d.WeekMoney = Value(weekStart, weekStart.AddDays(7));
                d.TodayMoney = Value(d.Day, d.Day.AddDays(1));
            }

            insightsFrom = from;
            mode = DialMode.Insights;
            dial.ShowInsights(d);
        }

        void HandleGesture(GestureKind g)
        {
            if (mode == DialMode.Insights)
            {
                // any gesture leaves the insights: back to the ring they were opened from;
                // opened with the dial closed, a tap closes them and a turn opens the ring
                if (insightsFrom == DialMode.Projects)
                {
                    mode = DialMode.Projects;
                    ShowRing();
                    return;
                }
                mode = DialMode.Closed;
                if (g == GestureKind.Tap)
                {
                    dial.HideNow();
                    return;
                }
            }

            var running = Store.Running;
            int dir = g == GestureKind.RotateNext ? 1 : -1;

            if (g != GestureKind.Tap)
            {
                switch (mode)
                {
                    case DialMode.Closed:
                    {
                        // the first step opens the ring on the current project, inside its folder (and team) if it has one
                        var current = Store.ProjectOf(running) ?? Store.FindIn(Store.Data.LastTeamId, Store.Data.LastProjectId);
                        OpenRing(current?.ParentId, current?.Id, current?.TeamId);
                        break;
                    }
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
                        dialFolderId = null;
                        dialTeamId = null;
                        dialTeamList = false;
                        dialItems = SettingsItems();
                        selIndex = 0;
                        mode = DialMode.SettingsMenu;
                        ShowRing(8);
                    }
                    else if (item.Id == BackId)
                    {
                        // one level up, on the item we came from
                        if (dialFolderId != null) OpenRing(null, dialFolderId, dialTeamId);
                        else if (dialTeamId != null && Store.Teams.Count > 1) OpenRing(null, TeamPrefix + dialTeamId, null, true);
                        else OpenRing(null, TeamItemId);
                    }
                    else if (item.Id == TeamItemId) OpenTeam();
                    else if (item.Id.StartsWith(TeamPrefix))
                    {
                        var t = Store.Team(int.TryParse(item.Id.Substring(TeamPrefix.Length), out var tid) ? tid : (int?)null);
                        if (t != null) OpenTeamRoot(t);
                    }
                    else if (item.Folder)
                    {
                        var children = Store.ChildrenIn(dialTeamId, item.Id);
                        if (children.Count == 0)
                            DialMessage(item.Name, Loc.T(dialTeamId == null ? "EmptyFolder" : "NoTeamProjects"));
                        else
                        {
                            // open on the running / last project if it is in this folder
                            var current = Store.ProjectOf(running) ?? Store.FindIn(Store.Data.LastTeamId, Store.Data.LastProjectId);
                            bool here = current != null && current.TeamId == dialTeamId && current.ParentId == item.Id;
                            OpenRing(item.Id, here ? current.Id : children[0].Id, dialTeamId);
                        }
                    }
                    else if (running != null && running.ProjectId == item.Id && running.TeamId == dialTeamId) StopTimer();
                    else StartTimer(item.Id, dialTeamId);
                    break;
                }
                case DialMode.SettingsMenu:
                {
                    var item = dialItems[Math.Clamp(selIndex, 0, dialItems.Count - 1)];
                    if (item.Id == RotationId || item.Id == MinEntryId || item.Id == GraceId)
                    {
                        editKey = item.Id;
                        editValue = item.Id == RotationId ? Store.Data.Settings.StepsPerTurn
                            : item.Id == GraceId ? Store.Data.Settings.GraceSeconds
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
                    else if (editKey == GraceId) Store.SetGraceSeconds(editValue);
                    else if (Store.SetMinEntrySeconds(editValue))
                    {
                        ScheduleSync(); // the website uses the same value
                    }
                    Store.Save();
                    main.RefreshSettings();
                    DialMessage(Loc.T("Saved"), Loc.F("SavedFmt",
                        Loc.T(editKey == RotationId ? "SetRotation" : editKey == GraceId ? "SetGrace" : "SetMinEntry"),
                        FormatSetting(editKey, editValue)));
                    break;
                }
                default: // dial closed
                    if (running != null) StopTimer();
                    else
                    {
                        var last = Store.NextProject;
                        if (last == null) DialMessage(Loc.T("NoProjectsDial"), Loc.T("CreateInApp"));
                        else StartTimer(last.Id, last.TeamId);
                    }
                    break;
            }
        }

        void Tick()
        {
            main.UpdateTimer();
            UpdateTray();
            UpdateWidget();
            var r = Store.Running;
            dial.UpdateLive(DialRunningId(), r != null ? DateTime.Now - r.Start : (TimeSpan?)null);
        }

        /// <summary>Shows the widget (running project, time, amount) while the main window is hidden, if wanted.</summary>
        void UpdateWidget()
        {
            if (widget == null) return;
            bool show = Store.Data.Settings.ShowWidget && (!main.IsVisible || main.WindowState == WindowState.Minimized);
            if (!show)
            {
                if (widget.IsVisible) widget.Hide();
                return;
            }
            var r = Store.Running;
            var now = DateTime.Now;
            string amount = null;
            bool cost = false;
            if (r != null && Store.ShowAmounts)
            {
                var v = Store.EntryValue(r, now - r.Start);
                if (v != null)
                {
                    amount = Money.Format(v.Value.Cents, v.Value.Currency);
                    cost = v.Value.Cents < 0;
                }
            }
            var p = Store.ProjectOf(r);
            widget.Update(Store.FullName(p), Ui.BrushOf(p?.Color), r == null ? (TimeSpan?)null : now - r.Start, amount, cost);
            if (widget.IsVisible) return;
            if (!widgetPlaced) widget.Place(Store.Data.Settings.WidgetLeft, Store.Data.Settings.WidgetTop); // before showing: no jump
            widget.Show();
            if (!widgetPlaced)
            {
                widget.Place(Store.Data.Settings.WidgetLeft, Store.Data.Settings.WidgetTop); // again, with its real size
                widgetPlaced = true;
            }
        }

        /// <summary>Widget setting (from the settings, or "Hide the widget" in its menu).</summary>
        public void SetShowWidget(bool on)
        {
            if (Store.Data.Settings.ShowWidget == on) return;
            Store.Data.Settings.ShowWidget = on;
            Store.Save();
            UpdateWidget();
            main.RefreshSettings();
        }

        void UpdateTray()
        {
            var r = Store.Running;
            tray.Icon = r != null ? iconRunning : iconIdle;
            stopItem.Enabled = r != null;
            string text = "Tiller Reborn";
            if (r != null) text = $"▶ {Store.FullName(Store.ProjectOf(r))} {Fmt.Clock(DateTime.Now - r.Start)}";
            tray.Text = text.Length > 63 ? text.Substring(0, 63) : text;
        }

        // ------------------------------------------------------------ account and sync

        void ScheduleSync()
        {
            if (!Store.Data.Sync.SignedIn) return;
            if (Syncing) { syncAgain = true; return; }
            syncSoon.Stop();
            syncSoon.Start();
        }

        /// <summary>Automatic sync, unless it is paused after errors.</summary>
        void SyncIfDue()
        {
            if (DateTime.UtcNow >= syncPausedUntil) SyncNow();
        }

        void PauseSync(TimeSpan delay) => syncPausedUntil = DateTime.UtcNow + delay;

        /// <summary>After an error: wait 20 s, then 40 s, 80 s… up to 10 minutes (plus a few random
        /// seconds, so that many PCs do not all come back at the same moment).</summary>
        void BackOff(TimeSpan? serverAsked = null)
        {
            syncFailures++;
            double seconds = Math.Min(600, 20 * Math.Pow(2, Math.Min(syncFailures - 1, 10)));
            var delay = TimeSpan.FromSeconds(seconds + Jitter.Next(0, 5));
            if (serverAsked > delay) delay = serverAsked.Value;
            PauseSync(delay);
        }

        /// <summary>Sends local changes and receives the others. Does nothing when signed out.</summary>
        public async void SyncNow()
        {
            var st = Store.Data.Sync;
            if (!st.SignedIn) return;
            if (Syncing) { syncAgain = true; return; }
            Syncing = true;
            syncAgain = false;
            main.RefreshSync();

            bool changed = false;
            int minEntryBefore = Store.Data.Settings.MinEntrySeconds;
            var token = st.Token;
            bool personalSent = st.PersonalAccess; // otherwise the personal changes wait (teams only)
            bool personal = true;
            try
            {
                var server = SyncClient.Server(st);
                var started = Store.Stamp();
                long cursor = st.Cursor;
                SyncResponse r = null;
                foreach (var batch in Store.PendingChanges())
                {
                    batch.Cursor = cursor;
                    batch.TeamCursors = Store.TeamCursors();
                    r = await SyncClient.SyncAsync(server, token, batch);
                    changed |= Store.ApplyRemote(r, batch.Settings);
                    personal &= r.PersonalAccess != false;
                    cursor = r.Cursor;
                }
                while (r != null && (r.More || Store.TakeTeamResync()))
                {
                    r = await SyncClient.SyncAsync(server, token, new SyncRequest { Cursor = cursor, TeamCursors = Store.TeamCursors() });
                    changed |= Store.ApplyRemote(r);
                    personal &= r.PersonalAccess != false;
                    cursor = r.Cursor;
                }
                if (st.Token == token) // not signed out meanwhile
                {
                    st.PersonalAccess = personal;
                    Store.CompleteSync(started, cursor, personalSent && personal);
                }
                // no trial nor subscription, but in a team: the teams sync, the personal data stays on this PC
                SyncError = personal ? null : Loc.T("SyncTeamsOnly");
                syncFailures = 0;
                syncPausedUntil = DateTime.MinValue;
            }
            catch (ApiException ex) when (ex.Status == 401)
            {
                // session removed (from the website, or password changed)
                if (st.Token == token) Store.SignOut();
                Account = null;
                SyncError = Loc.T("SyncSignedOut");
                changed = true; // the teams are gone
            }
            catch (ApiException ex) when (ex.Status == 402)
            {
                SyncError = Loc.T("SyncExpired");
                PauseSync(TimeSpan.FromMinutes(2)); // no use asking every 20 s; "Sync now" after subscribing
                RefreshAccount();
            }
            catch (ApiException ex) when (ex.Status == 429)
            {
                SyncError = Loc.T("SyncThrottled");
                BackOff(ex.RetryAfter ?? TimeSpan.FromMinutes(1));
            }
            catch (ApiException ex) when (ex.Code == "insecure_server")
            {
                SyncError = Loc.T("SignInInsecureServer");
                PauseSync(TimeSpan.FromMinutes(30));
            }
            catch (ApiException ex) when (ex.Code == "quota_exceeded")
            {
                SyncError = Loc.T("SyncQuota");
                PauseSync(TimeSpan.FromMinutes(30));
            }
            catch (ApiException ex)
            {
                SyncError = Loc.F("SyncFailedFmt", ex.Code);
                BackOff(ex.RetryAfter);
            }
            catch (Exception)
            {
                SyncError = Loc.T("SyncOffline"); // offline, server down… retried later, less and less often
                BackOff();
            }
            finally
            {
                Syncing = false;
            }

            if (changed)
            {
                device.SetLed(Store.Running != null); // a timer may have been started or stopped elsewhere
                RefreshAll();
            }
            if (Store.Data.Settings.MinEntrySeconds != minEntryBefore) main.RefreshSettings(); // changed on the website
            main.RefreshSync();
            if (syncAgain || ((SyncError == null || !personal) && Store.Data.Sync.SignedIn && Store.HasPendingChanges))
            {
                syncAgain = false;
                syncSoon.Stop();
                syncSoon.Start();
            }
        }

        /// <summary>Signs in on the server; throws ApiException (or a network error) for the UI to show.</summary>
        public async Task SignInAsync(string serverUrl, string email, string password)
        {
            var server = SyncClient.Normalize(serverUrl);
            var (token, user) = await SyncClient.LoginAsync(server, email, password);
            Store.SignIn(server, user?.Email ?? email, token);
            Account = user;
            SyncError = null;
            main.RefreshSync();
            SyncNow();
        }

        /// <summary>Sign-in through the browser (BrowserSignIn): same result as SignInAsync.</summary>
        public async Task SignInWithBrowserAsync(string serverUrl, System.Threading.CancellationToken cancel)
        {
            var server = SyncClient.Normalize(serverUrl);
            var (token, user) = await BrowserSignIn.RunAsync(server, cancel);
            Store.SignIn(server, user?.Email ?? "", token);
            Account = user;
            SyncError = null;
            main.RefreshSync();
            ShowMain(); // the browser had the focus: back to the app
            SyncNow();
        }

        public async void SignOut()
        {
            var st = Store.Data.Sync;
            var server = SyncClient.Server(st);
            var token = st.Token;
            Store.SignOut();
            Account = null;
            SyncError = null;
            device.SetLed(Store.Running != null); // a team timer is gone with the teams
            RefreshAll();
            main.RefreshSync();
            try { await SyncClient.LogoutAsync(server, token); } catch { } // best effort: the token is gone here anyway
        }

        /// <summary>Reloads trial / subscription info (Settings page).</summary>
        public async void RefreshAccount()
        {
            var st = Store.Data.Sync;
            if (!st.SignedIn) return;
            try
            {
                Account = await SyncClient.MeAsync(SyncClient.Server(st), st.Token);
                main.RefreshSync();
            }
            catch { } // shown at the next sync if it matters
        }

        // ------------------------------------------------------------ updates

        public void SetCheckUpdates(bool on)
        {
            Store.Data.Settings.CheckUpdates = on;
            Store.Save();
            if (on) CheckForUpdates(false);
        }

        /// <summary>manual = clicked by the user: shows progress and errors, ignores the automatic setting.</summary>
        public async void CheckForUpdates(bool manual)
        {
            if (UpdateState == UpdateState.Checking || UpdateState == UpdateState.Downloading) return;
            if (!manual && (!Store.Data.Settings.CheckUpdates || Updater.IsDevBuild)) return;

            var before = UpdateState;
            if (manual) { UpdateState = UpdateState.Checking; main.RefreshUpdate(); }
            try
            {
                UpdateAvailable = await Updater.CheckAsync();
                UpdateState = UpdateAvailable != null ? UpdateState.Available : UpdateState.UpToDate;
            }
            catch (Exception ex)
            {
                // a failed automatic check (offline…) stays silent
                if (manual) { UpdateState = UpdateState.Failed; UpdateError = Loc.F("UpdCheckFailedFmt", ex.Message); }
                else UpdateState = before;
            }
            main.RefreshUpdate();
            BuildTrayMenu();

            // tell once per version, in the notification area
            var v = UpdateAvailable?.Version.ToString(3);
            if (v != null && v != notifiedVersion && !manual)
            {
                notifiedVersion = v;
                tray.ShowBalloonTip(10000, Loc.F("UpdBalloonTitleFmt", v), Loc.T("UpdBalloonText"), Forms.ToolTipIcon.Info);
            }
        }

        public async void InstallUpdate()
        {
            var info = UpdateAvailable;
            if (info == null || UpdateState == UpdateState.Downloading) return;
            if (!Updater.CanSelfUpdate || info.AssetUrl == null)
            {
                OpenUrl(info.PageUrl ?? Updater.ReleasesUrl);
                return;
            }

            UpdateState = UpdateState.Downloading;
            UpdateProgress = 0;
            main.RefreshUpdate();
            var progress = new Progress<double>(p => { UpdateProgress = p; main.RefreshUpdate(); });
            try
            {
                Store.Save(); // a running timer is kept and resumed by the new version
                await Updater.InstallAsync(info, !main.IsVisible, progress);
                Quit();
            }
            catch (Exception ex)
            {
                UpdateState = UpdateState.Failed;
                UpdateError = Loc.F("UpdFailedFmt", ex.Message);
                main.RefreshUpdate();
            }
        }

        public static void OpenUrl(string url)
        {
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true }); }
            catch { }
        }

        void ShowSettings()
        {
            ShowMain();
            main.ShowPage("settings");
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

        /// <summary>Icon from Assets/, at the size Windows uses in the notification area.</summary>
        static Drawing.Icon LoadIcon(string file)
        {
            var res = GetResourceStream(new Uri("pack://application:,,,/Assets/" + file));
            using (var s = res.Stream)
                return new Drawing.Icon(s, Forms.SystemInformation.SmallIconSize);
        }
    }
}
