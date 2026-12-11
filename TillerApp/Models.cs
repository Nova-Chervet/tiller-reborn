using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace TillerApp
{
    public class Project
    {
        public string Id { get; set; }
        public string Name { get; set; }
        /// <summary>Hex colour, e.g. "#4FC3F7".</summary>
        public string Color { get; set; }
        public DateTime Created { get; set; }
        /// <summary>A folder groups projects: it has no time of its own, its total is the sum of its projects.</summary>
        public bool IsFolder { get; set; }
        /// <summary>Id of the folder this project belongs to (null = top level). Only one level: folders have no parent.</summary>
        public string ParentId { get; set; }
        /// <summary>Display order among its siblings (top level, or the projects of one folder).
        /// Ties (e.g. data from before ordering existed) fall back to creation date, then name.</summary>
        public int Position { get; set; }
        /// <summary>Hourly rate (optional): Money.Income or Money.Cost; null = none of its own (a project then takes
        /// its folder's); Money.None (projects) = no amount, even in a folder with a rate.</summary>
        public string RateKind { get; set; }
        /// <summary>Amount per hour (2 decimals), with RateKind.</summary>
        public decimal? Rate { get; set; }
        /// <summary>ISO currency code of the rate; null = the folder's, else the account's (Settings.Currency).</summary>
        public string Currency { get; set; }
        /// <summary>UTC time of the last change, for sync ("last change wins").</summary>
        public DateTime? Updated { get; set; }
        /// <summary>Team the folder / project belongs to (see Team.cs); null = personal.</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public int? TeamId { get; set; }
    }

    /// <summary>Project colours offered in the app (readable with white text, nice on dark and light themes).</summary>
    public static class Palette
    {
        public static readonly string[] Colors =
        {
            "#4FC3F7", "#7986CB", "#9575CD", "#F06292", "#E57373",
            "#FF8A65", "#FFB74D", "#DCE775", "#81C784", "#4DB6AC",
        };

        public static string Next(IList<Project> existing)
        {
            var used = new HashSet<string>(existing.Select(p => p.Color));
            return Colors.FirstOrDefault(c => !used.Contains(c)) ?? Colors[existing.Count % Colors.Length];
        }
    }

    public class TimeEntry
    {
        public string Id { get; set; }
        public string ProjectId { get; set; }
        public DateTime Start { get; set; }
        public DateTime? End { get; set; }
        /// <summary>Short comment on what the time was for (max NoteMax characters), or null.</summary>
        public string Note { get; set; }
        /// <summary>Rate this entry is valued at, copied from its project when the project's rate changed
        /// (the hours already tracked keep their value). All null = follows the project's current rate.</summary>
        public string RateKind { get; set; }
        public decimal? Rate { get; set; }
        /// <summary>Always a real code here (never "account default").</summary>
        public string Currency { get; set; }
        /// <summary>UTC time of the last change, for sync ("last change wins").</summary>
        public DateTime? Updated { get; set; }
        /// <summary>Team of the entry (its project is a team project); null = personal.</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public int? TeamId { get; set; }
        /// <summary>Team entries seen by the leader: the member who tracked it; null = mine.</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public long? UserId { get; set; }
        /// <summary>Time of a member whose account was deleted (given to the leader).</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public bool FormerMember { get; set; }

        /// <summary>Same limit as the website and the server.</summary>
        public const int NoteMax = 50;

        /// <summary>Trimmed, single spaces, cut to NoteMax; empty -> null.</summary>
        public static string CleanNote(string note)
        {
            if (note == null) return null;
            note = string.Join(" ", note.Split((char[])null, StringSplitOptions.RemoveEmptyEntries));
            if (note.Length > NoteMax) note = note.Substring(0, NoteMax);
            return note.Length == 0 ? null : note;
        }
    }

    /// <summary>An hourly rate: kind (Money.Income / Money.Cost), cents per hour, currency code.</summary>
    public class RateInfo
    {
        public string Kind { get; init; }
        public long Cents { get; init; }
        public string Currency { get; init; }
        /// <summary>Id of the folder this rate comes from (project without a rate of its own), else null.</summary>
        public string From { get; init; }
        public bool IsCost => Kind == Money.Cost;
        public bool SameAs(RateInfo o) => o != null && o.Kind == Kind && o.Cents == Cents && o.Currency == Currency;
    }

    /// <summary>Hourly rates and amounts. Same rules, list and limits as the website and the server:
    /// amount of an entry = rate x duration, rounded to the cent; totals per currency (never CHF + EUR);
    /// costs count as negative.</summary>
    public static class Money
    {
        public const string Income = "income", Cost = "cost";
        /// <summary>On a project: no amount at all, even in a folder that has a rate.</summary>
        public const string None = "none";
        public const string DefaultCurrency = "CHF";
        public static readonly string[] Currencies =
            { "CHF", "EUR", "USD", "GBP", "CAD", "AUD", "JPY", "SEK", "NOK", "DKK", "PLN", "CZK", "RUB" };
        public const decimal RateMax = 99999999.99m;

        public static bool IsKind(string kind) => kind == Income || kind == Cost;

        public static bool IsCurrency(string code) =>
            code != null && code.Length == 3 && code.All(c => c >= 'A' && c <= 'Z');

        public static long Cents(decimal rate) => (long)Math.Round(rate * 100m, MidpointRounding.AwayFromZero);

        /// <summary>"150", "87.50", "87,5", "1'250" -> true and the rate. Empty, negative, 3 decimals, too big -> false.</summary>
        public static bool TryParseRate(string text, out decimal rate)
        {
            rate = 0;
            var s = new string((text ?? "").Where(c => !char.IsWhiteSpace(c) && c != '\'' && c != '’').ToArray()).Replace(',', '.');
            if (s.Length == 0 || s.Count(c => c == '.') > 1 || s.Any(c => c != '.' && (c < '0' || c > '9'))) return false;
            if (s.StartsWith(".") || s.EndsWith(".")) return false;
            int dot = s.IndexOf('.');
            if (dot >= 0 && s.Length - dot - 1 > 2) return false;
            if (!decimal.TryParse(s, System.Globalization.NumberStyles.AllowDecimalPoint,
                    System.Globalization.CultureInfo.InvariantCulture, out rate)) return false;
            return rate <= RateMax;
        }

        /// <summary>The rate as typed in the project dialog: "150", "87.50".</summary>
        public static string RateInput(decimal? rate) =>
            rate == null ? "" : (rate.Value % 1 == 0 ? rate.Value.ToString("0", System.Globalization.CultureInfo.InvariantCulture)
                                                      : rate.Value.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture));

        /// <summary>Amount of a duration at this rate, in cents (negative for a cost).</summary>
        public static long Value(RateInfo r, TimeSpan d)
        {
            var cents = (long)Math.Round(r.Cents * (decimal)Math.Max(0, d.TotalSeconds) / 3600m, MidpointRounding.AwayFromZero);
            return r.IsCost ? -cents : cents;
        }

        public static void Add(Dictionary<string, long> totals, string currency, long cents)
        {
            totals.TryGetValue(currency, out var t);
            totals[currency] = t + cents;
        }

        /// <summary>"1'250 CHF", "-42.50 CHF"; signed: "+1'250 CHF".</summary>
        public static string Format(long cents, string currency, bool signed = false)
        {
            var amount = Math.Abs(cents) / 100m;
            var text = amount.ToString(cents % 100 == 0 ? "#,0" : "#,0.00", Loc.Culture) + " " + currency;
            return cents < 0 ? "-" + text : signed && cents > 0 ? "+" + text : text;
        }

        /// <summary>Totals per currency, "1'250 CHF · 30 EUR"; "" when there is none.</summary>
        public static string Format(Dictionary<string, long> totals, bool signed = false) =>
            string.Join(" · ", totals.Where(t => t.Value != 0 || totals.Count == 1)
                .OrderBy(t => t.Key, StringComparer.Ordinal)
                .Select(t => Format(t.Value, t.Key, signed)));

        /// <summary>"150 CHF / h", "-20 CHF / h" for a cost.</summary>
        public static string RateText(RateInfo r) =>
            r == null ? "" : Format(r.IsCost ? -r.Cents : r.Cents, r.Currency) + " / h";
    }

    /// <summary>Something deleted here that the server must hear about. Kept until the next successful sync.</summary>
    public class Tombstone
    {
        public bool IsProject { get; set; }
        public string Id { get; set; }
        public DateTime Updated { get; set; }
        // entries: last known values (the server needs them to store the deletion)
        public string ProjectId { get; set; }
        public DateTime? Start { get; set; }
        public DateTime? End { get; set; }
        /// <summary>Entry of a team (null = personal).</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public int? TeamId { get; set; }
    }

    /// <summary>Account and sync state. Empty Token = not signed in, the app stays 100 % local.</summary>
    public class SyncState
    {
        /// <summary>Server address; empty = SyncClient.DefaultServer.</summary>
        public string ServerUrl { get; set; }
        public string Email { get; set; }

        /// <summary>Session token. Never written in clear: see TokenProtected.</summary>
        [JsonIgnore]
        public string Token { get; set; }

        /// <summary>The token encrypted with Windows (DPAPI) for this Windows user: a copy of data.json
        /// (backup, other account, malware reading files) does not give access to the account.</summary>
        public string TokenProtected
        {
            get => TokenVault.Protect(Token);
            set => Token = TokenVault.Unprotect(value) ?? Token;
        }

        /// <summary>Clear token written by older versions: read once, then saved encrypted.</summary>
        [JsonPropertyName("Token")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string LegacyToken
        {
            get => null;
            set { if (!string.IsNullOrEmpty(value) && Token == null) Token = value; }
        }
        /// <summary>Last change number received from the server.</summary>
        public long Cursor { get; set; }
        /// <summary>Local changes made before this UTC time have been sent.</summary>
        public DateTime? PushedUntil { get; set; }
        /// <summary>Same for the team records (they still sync when the personal data does not: see PersonalAccess).</summary>
        public DateTime? TeamsPushedUntil { get; set; }
        /// <summary>False when the server said the account has no trial nor subscription but is in a team:
        /// only the teams sync, the personal changes wait here.</summary>
        public bool PersonalAccess { get; set; } = true;
        public DateTime? LastSync { get; set; }

        public bool SignedIn => !string.IsNullOrEmpty(Token);
    }

    /// <summary>Encrypts the session token with DPAPI (current Windows user only).</summary>
    static class TokenVault
    {
        static readonly byte[] Entropy = Encoding.UTF8.GetBytes("TillerReborn.SyncToken.v1");

        public static string Protect(string token)
        {
            if (string.IsNullOrEmpty(token)) return null;
            try
            {
                var data = ProtectedData.Protect(Encoding.UTF8.GetBytes(token), Entropy, DataProtectionScope.CurrentUser);
                return Convert.ToBase64String(data);
            }
            catch (CryptographicException) { return null; }
        }

        /// <summary>null if it cannot be decrypted (file copied from another user or PC): signed out.</summary>
        public static string Unprotect(string value)
        {
            if (string.IsNullOrEmpty(value)) return null;
            try
            {
                var data = ProtectedData.Unprotect(Convert.FromBase64String(value), Entropy, DataProtectionScope.CurrentUser);
                return Encoding.UTF8.GetString(data);
            }
            catch (Exception e) when (e is CryptographicException || e is FormatException) { return null; }
        }
    }

    /// <summary>Settings adjustable from the Tiller itself (dial > Settings).</summary>
    public class AppSettings
    {
        public const int MinStepsPerTurn = 4, MaxStepsPerTurn = 20;
        public const int MaxMinEntrySeconds = 60;
        public const int MinTapMs = 40, MaxTapMs = 200;
        public const int MaxGraceSeconds = 60;
        public const int MaxIdleMinutes = 120;

        /// <summary>Rotation sensitivity: how many dial entries one full turn goes through.</summary>
        public int StepsPerTurn { get; set; } = 10;
        /// <summary>Tap sensitivity: a contact shorter than this (ms) is a brush, not a tap.</summary>
        public int TapMinMs { get; set; } = 100;
        /// <summary>Entries shorter than this are discarded when the timer stops (0 = keep all).
        /// Synced with the account: the website uses the same value.</summary>
        public int MinEntrySeconds { get; set; } = 5;
        /// <summary>Grace delay: restarting the same project less than this many seconds after stopping it
        /// resumes the stopped entry instead of making a new one (0 = off). This PC only, not synced.</summary>
        public int GraceSeconds { get; set; } = 10;
        /// <summary>Away detection: while a timer runs, this many minutes without keyboard or mouse (or a locked /
        /// sleeping PC) make the app ask, on return, what to do with that time (0 = off). Synced with the account.</summary>
        public int IdleMinutes { get; set; } = 10;
        /// <summary>UTC time the synced settings (MinEntrySeconds, Currency, HideAmounts) were last changed
        /// (here or, through sync, elsewhere); null = never. The name stays for data.json written by older versions.</summary>
        public DateTime? MinEntryUpdated { get; set; }
        /// <summary>Currency of the projects that do not choose one (synced with the account).</summary>
        public string Currency { get; set; } = Money.DefaultCurrency;
        /// <summary>Hide the amounts (hourly rates) everywhere (synced with the account).</summary>
        public bool HideAmounts { get; set; }
        /// <summary>Colour theme of the app on this PC: "system" (default: like Windows), "dark" or "light".</summary>
        public string Theme { get; set; } = "system";
        public static readonly string[] Themes = { "dark", "light", "system" };
        /// <summary>Show the timer widget (always on top) while the main window is minimised / in the tray.</summary>
        public bool ShowWidget { get; set; }
        /// <summary>Where the widget was dragged (screen units); null = bottom right of the main screen.</summary>
        public double? WidgetLeft { get; set; }
        public double? WidgetTop { get; set; }
        /// <summary>Look for new versions on GitHub at startup and every few hours.</summary>
        public bool CheckUpdates { get; set; } = true;

        // Timeular cube (this PC only, not synced: the cube sits next to one computer)
        /// <summary>Look for the cube over Bluetooth.</summary>
        public bool TimeularEnabled { get; set; }
        /// <summary>Bluetooth address of the cube, found by its name the first time (null = search again).</summary>
        public ulong? TimeularAddress { get; set; }
        /// <summary>Project of each face (1..8); a face without an entry has no project.</summary>
        public List<CubeFace> TimeularFaces { get; set; } = new List<CubeFace>();
    }

    /// <summary>A face of the Timeular cube and the project it runs (TeamId: a team project). A face can also be a
    /// folder: on it, the other faces run the folder's projects (Inside) until the cube goes back on its dock.</summary>
    public class CubeFace
    {
        public int Face { get; set; }
        public string ProjectId { get; set; }
        public int? TeamId { get; set; }
        /// <summary>Folder face: project of each other face while in the folder.</summary>
        public List<CubeFace> Inside { get; set; }
    }

    public class StoreData
    {
        public List<Project> Projects { get; set; } = new List<Project>();
        public List<TimeEntry> Entries { get; set; } = new List<TimeEntry>();
        public string LastProjectId { get; set; }
        /// <summary>Team of LastProjectId (null = personal project).</summary>
        public int? LastTeamId { get; set; }
        /// <summary>Teams of the signed-in account (Team.cs): kept only while signed in.</summary>
        public List<TeamSpace> Teams { get; set; } = new List<TeamSpace>();
        public string Language { get; set; } = "en";
        public AppSettings Settings { get; set; } = new AppSettings();
        public List<Tombstone> Tombstones { get; set; } = new List<Tombstone>();
        public SyncState Sync { get; set; } = new SyncState();
    }

    /// <summary>Local data, stored as JSON in %APPDATA%\TillerNova\data.json</summary>
    public partial class Store
    {
        public StoreData Data { get; private set; }
        /// <summary>Set when data.json could not be read: (error message, backup path).</summary>
        public (string Message, string Backup)? LoadError { get; private set; }

        public static string Dir =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "TillerNova");
        static string FilePath => Path.Combine(Dir, "data.json");
        static readonly JsonSerializerOptions Opts = new JsonSerializerOptions { WriteIndented = true };

        public static Store Load()
        {
            var s = new Store();
            try
            {
                if (File.Exists(FilePath))
                    s.Data = JsonSerializer.Deserialize<StoreData>(File.ReadAllText(FilePath), Opts);
            }
            catch (Exception ex)
            {
                var backup = FilePath + ".corrompu-" + DateTime.Now.ToString("yyyyMMdd-HHmmss");
                try { File.Copy(FilePath, backup); } catch { }
                s.LoadError = (ex.Message, backup);
            }
            if (s.Data == null) s.Data = new StoreData();
            if (s.Data.Projects == null) s.Data.Projects = new List<Project>();
            if (s.Data.Entries == null) s.Data.Entries = new List<TimeEntry>();
            if (s.Data.Settings == null) s.Data.Settings = new AppSettings();
            if (s.Data.Tombstones == null) s.Data.Tombstones = new List<Tombstone>();
            if (s.Data.Sync == null) s.Data.Sync = new SyncState();
            s.LoadTeams();
            // data from before sync: everything counts as changed now, so the first sync sends it all
            var stamp = Stamp();
            foreach (var p in s.Data.Projects) if (p.Updated == null) p.Updated = stamp;
            foreach (var e in s.Data.Entries) if (e.Updated == null) e.Updated = stamp;
            // projects created before colours existed get one from the palette
            for (int i = 0; i < s.Data.Projects.Count; i++)
                if (string.IsNullOrEmpty(s.Data.Projects[i].Color))
                    s.Data.Projects[i].Color = Palette.Colors[i % Palette.Colors.Length];
            // folders: one level only, and a project's parent must be an existing folder
            var folderIds = new HashSet<string>(s.Data.Projects.Where(p => p.IsFolder).Select(p => p.Id));
            foreach (var p in s.Data.Projects)
                if (p.ParentId != null && (p.IsFolder || !folderIds.Contains(p.ParentId))) { p.ParentId = null; p.Updated = stamp; }
            if (s.Data.LastProjectId != null && folderIds.Contains(s.Data.LastProjectId)) s.Data.LastProjectId = null;
            var st = s.Data.Settings;
            st.StepsPerTurn = Math.Clamp(st.StepsPerTurn, AppSettings.MinStepsPerTurn, AppSettings.MaxStepsPerTurn);
            st.MinEntrySeconds = Math.Clamp(st.MinEntrySeconds, 0, AppSettings.MaxMinEntrySeconds);
            st.GraceSeconds = Math.Clamp(st.GraceSeconds, 0, AppSettings.MaxGraceSeconds);
            st.IdleMinutes = Math.Clamp(st.IdleMinutes, 0, AppSettings.MaxIdleMinutes);
            if (!Money.IsCurrency(st.Currency)) st.Currency = Money.DefaultCurrency; // data from before rates existed
            if (!AppSettings.Themes.Contains(st.Theme)) st.Theme = "system"; // data from before the setting existed
            if (st.TapMinMs == 0) st.TapMinMs = new AppSettings().TapMinMs; // data from before the setting existed
            st.TapMinMs = Math.Clamp(st.TapMinMs, AppSettings.MinTapMs, AppSettings.MaxTapMs);
            // a value chosen before the setting was synced counts as changed now, so it reaches the account
            if (st.MinEntryUpdated == null && st.MinEntrySeconds != new AppSettings().MinEntrySeconds) st.MinEntryUpdated = stamp;
            return s;
        }

        /// <summary>Raised after every change to projects or entries (not settings): the app syncs a few seconds later.</summary>
        public event Action DataChanged;

        /// <summary>Now in UTC, rounded to the microsecond (what the server keeps), so timestamps compare exactly.</summary>
        public static DateTime Stamp()
        {
            var t = DateTime.UtcNow;
            return new DateTime(t.Ticks - t.Ticks % 10, DateTimeKind.Utc);
        }

        /// <summary>Save after a change to projects or entries.</summary>
        void Commit()
        {
            Save();
            DataChanged?.Invoke();
        }

        void Bury(Project p) =>
            Data.Tombstones.Add(new Tombstone { IsProject = true, Id = p.Id, Updated = Stamp() });

        void Bury(TimeEntry e) =>
            Data.Tombstones.Add(new Tombstone { Id = e.Id, Updated = Stamp(), ProjectId = e.ProjectId, Start = e.Start, End = e.End, TeamId = e.TeamId });

        public void Save()
        {
            Directory.CreateDirectory(Dir);
            var tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(Data, Opts));
            File.Move(tmp, FilePath, true);
        }

        public Project Find(string id) =>
            id == null ? null : Data.Projects.FirstOrDefault(p => p.Id == id);

        /// <summary>The running entry: personal or on a team project (one timer at most, across all spaces).</summary>
        public TimeEntry Running => AllMine.FirstOrDefault(e => e.End == null);

        // ------------------------------------------------------------ folders

        public bool IsFolder(string id) => Find(id)?.IsFolder == true;

        static List<Project> InOrder(IEnumerable<Project> projects) =>
            projects.OrderBy(p => p.Position).ThenBy(p => p.Created).ThenBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).ToList();

        public List<Project> TopLevel => InOrder(Data.Projects.Where(p => p.ParentId == null));

        public List<Project> ChildrenOf(string folderId) =>
            folderId == null ? new List<Project>() : InOrder(Data.Projects.Where(p => p.ParentId == folderId));

        List<Project> SiblingsOf(Project p) => p.ParentId == null ? TopLevel : ChildrenOf(p.ParentId);

        /// <summary>Position that puts a new item last among the items of that folder (null = top level).</summary>
        int NextPosition(string folderId) =>
            Data.Projects.Where(p => p.ParentId == folderId).Select(p => p.Position).DefaultIfEmpty(0).Max() + 1;

        /// <summary>Can the project / folder move one place up (dir = -1) or down (+1) among its siblings?</summary>
        public bool CanMove(string id, int dir)
        {
            var p = Find(id);
            if (p == null) return false;
            var sibs = SiblingsOf(p);
            int j = sibs.FindIndex(x => x.Id == id) + dir;
            return j >= 0 && j < sibs.Count;
        }

        /// <summary>Moves a project or folder one place up (dir = -1) or down (+1) among its siblings.
        /// The siblings are renumbered 1..n; only those whose position changed count as changed (synced).</summary>
        public bool Reorder(string id, int dir)
        {
            var p = Find(id);
            if (p == null) return false;
            var sibs = SiblingsOf(p);
            int i = sibs.FindIndex(x => x.Id == id), j = i + dir;
            if (i < 0 || j < 0 || j >= sibs.Count) return false;
            (sibs[i], sibs[j]) = (sibs[j], sibs[i]);
            var stamp = Stamp();
            for (int k = 0; k < sibs.Count; k++)
                if (sibs[k].Position != k + 1)
                {
                    sibs[k].Position = k + 1;
                    sibs[k].Updated = stamp;
                }
            Commit();
            return true;
        }

        public List<Project> Folders => Data.Projects.Where(p => p.IsFolder).ToList();

        /// <summary>Display order: top-level items, each folder followed by its projects.</summary>
        public List<Project> Ordered()
        {
            var list = new List<Project>();
            foreach (var p in TopLevel)
            {
                list.Add(p);
                if (p.IsFolder) list.AddRange(ChildrenOf(p.Id));
            }
            return list;
        }

        /// <summary>Projects a timer can run on (everything but folders), in display order.</summary>
        public List<Project> Trackable => Ordered().Where(p => !p.IsFolder).ToList();

        /// <summary>Project the Start button starts: the last one used (or selected), else the first one.</summary>
        public Project NextProject
        {
            get
            {
                var last = FindIn(Data.LastTeamId, Data.LastProjectId);
                if (last != null && !last.IsFolder && CanTrackIn(last.TeamId)) return last;
                return Trackable.FirstOrDefault() ?? Data.Teams.Where(t => !t.ReadOnly).SelectMany(t => TeamTrackable(t)).FirstOrDefault();
            }
        }

        /// <summary>"Folder › Project" for projects in a folder, else the name.</summary>
        public string FullName(Project p)
        {
            if (p == null) return null;
            var parent = FindIn(p.TeamId, p.ParentId);
            return parent == null ? p.Name : parent.Name + " › " + p.Name;
        }

        /// <summary>The project itself, plus its projects if it is a folder.</summary>
        HashSet<string> IdsUnder(string id)
        {
            var ids = new HashSet<string> { id };
            foreach (var c in ChildrenOf(id)) ids.Add(c.Id);
            return ids;
        }

        public void MoveProject(string id, string folderId)
        {
            var p = Find(id);
            if (p == null || p.IsFolder) return;
            if (folderId != null && !IsFolder(folderId)) folderId = null;
            if (p.ParentId == folderId) return;
            FreezeAround(() => // its rate may change with its folder: past hours keep the old one
            {
                p.Position = NextPosition(folderId); // last of its new folder
                p.ParentId = folderId;
                p.Updated = Stamp();
            });
            Commit();
        }

        // ------------------------------------------------------------ projects

        public Project AddProject(string name, string color = null, bool isFolder = false, string parentId = null)
        {
            var p = new Project
            {
                Id = Guid.NewGuid().ToString("N"),
                Name = name,
                Color = color ?? Palette.Next(Data.Projects),
                Created = DateTime.Now,
                IsFolder = isFolder,
                ParentId = !isFolder && parentId != null && IsFolder(parentId) ? parentId : null,
                Updated = Stamp()
            };
            p.Position = NextPosition(p.ParentId); // last of its folder (or of the top level)
            Data.Projects.Add(p);
            Commit();
            return p;
        }

        public void UpdateProject(string id, string name, string color)
        {
            var p = Find(id);
            if (p == null) return;
            p.Name = name;
            if (!string.IsNullOrEmpty(color)) p.Color = color;
            p.Updated = Stamp();
            Commit();
        }

        /// <summary>Deletes a project and its entries. Deleting a folder moves its projects back to the top level.</summary>
        public void DeleteProject(string id)
        {
            FreezeAround(() =>
            {
                int next = NextPosition(null);
                var folder = Find(id);
                bool rated = folder != null && folder.IsFolder && HasRate(folder);
                foreach (var c in ChildrenOf(id))
                {
                    // a folder's projects that took its rate keep it, as their own
                    if (rated && !HasRate(c) && c.RateKind != Money.None)
                    {
                        c.RateKind = folder.RateKind;
                        c.Rate = folder.Rate;
                        c.Currency = folder.Currency;
                    }
                    c.ParentId = null;
                    c.Position = next++;
                    c.Updated = Stamp();
                }
                foreach (var gone in Data.Projects.Where(x => x.Id == id)) Bury(gone);
                foreach (var gone in Data.Entries.Where(x => x.ProjectId == id)) Bury(gone);
                Data.Projects.RemoveAll(p => p.Id == id);
                Data.Entries.RemoveAll(e => e.ProjectId == id);
                if (Data.LastProjectId == id) Data.LastProjectId = null;
            });
            Commit();
        }

        /// <summary>Entries of a project (of all its projects for a folder), newest first.</summary>
        public List<TimeEntry> EntriesFor(string id)
        {
            var ids = IdsUnder(id);
            return Data.Entries.Where(e => ids.Contains(e.ProjectId)).OrderByDescending(e => e.Start).ToList();
        }

        /// <summary>Total of a project; for a folder, the sum of its projects.</summary>
        public TimeSpan TotalFor(string id)
        {
            var ids = IdsUnder(id);
            var t = TimeSpan.Zero;
            foreach (var e in Data.Entries)
                if (ids.Contains(e.ProjectId)) t += (e.End ?? DateTime.Now) - e.Start;
            return t;
        }

        public TimeEntry Start(string projectId)
        {
            if (IsFolder(projectId)) return null; // folders have no time of their own
            if (Running != null) Stop();
            var resumed = Resume(projectId, null);
            if (resumed != null) return resumed;
            var e = new TimeEntry { Id = Guid.NewGuid().ToString("N"), ProjectId = projectId, Start = WholeSecond(DateTime.Now), Updated = Stamp() };
            Data.Entries.Add(e);
            Data.LastProjectId = projectId;
            Data.LastTeamId = null;
            Commit();
            return e;
        }

        /// <summary>Changes the minimum entry length (clamped). Returns false if it is unchanged.
        /// Does not save; the caller saves and schedules a sync.</summary>
        public bool SetMinEntrySeconds(int seconds)
        {
            seconds = Math.Clamp(seconds, 0, AppSettings.MaxMinEntrySeconds);
            if (seconds == Data.Settings.MinEntrySeconds) return false;
            Data.Settings.MinEntrySeconds = seconds;
            Data.Settings.MinEntryUpdated = Stamp();
            return true;
        }

        // ------------------------------------------------------------ grace delay
        // A brush on the Tiller (or a double tap read as a tap) stops the timer by mistake: restarting the same
        // project within Settings.GraceSeconds carries on with the stopped entry instead of making a new line.

        /// <summary>The last entry stopped on this PC, while its grace delay may still run (not saved: an app restart ends it).</summary>
        class StoppedEntry
        {
            public string Id, ProjectId, Note;
            public int? TeamId;
            public DateTime Start, End;
            public bool Discarded;
            public DateTime At; // when it was stopped (DateTime.Now, not cut to the second)
        }
        StoppedEntry lastStopped;

        /// <summary>True when the last Start / StartTeam resumed the entry just stopped (grace delay) instead of a new one.</summary>
        public bool LastStartResumed { get; private set; }

        /// <summary>Within the grace delay after stopping this project (and nothing else started since):
        /// reopens the stopped entry, or, if it was discarded as too short, starts again from its start.
        /// Returns the running entry, or null for a normal start. Saves and commits when it resumes.</summary>
        TimeEntry Resume(string projectId, int? teamId)
        {
            var ls = lastStopped;
            lastStopped = null; // whatever happens now, a start ends the grace delay
            LastStartResumed = false;
            int grace = Data.Settings.GraceSeconds;
            if (ls == null || grace <= 0 || ls.ProjectId != projectId || ls.TeamId != teamId) return null;
            if ((DateTime.Now - ls.At).TotalSeconds > grace) return null;
            if (Running != null) return null;
            TimeEntry e;
            if (ls.Discarded)
            {
                // buried as too short: same start again, under a new id (the old one is a tombstone now)
                var list = teamId == null ? Data.Entries : Team(teamId)?.Entries;
                if (list == null) return null;
                e = new TimeEntry { Id = Guid.NewGuid().ToString("N"), ProjectId = projectId, Start = ls.Start, Note = ls.Note, TeamId = teamId };
                list.Add(e);
            }
            else
            {
                e = FindEntry(ls.Id);
                // edited or deleted meanwhile (here or elsewhere): leave it alone
                if (e == null || e.End != ls.End || e.ProjectId != projectId) return null;
                e.End = null;
            }
            // nothing may have been tracked after it meanwhile (another device, the website)
            if (AllMine.Any(o => o != e && o.Start >= ls.End))
            {
                if (ls.Discarded) ListOf(e)?.Remove(e); else e.End = ls.End;
                return null;
            }
            e.Updated = Stamp();
            Data.LastProjectId = projectId;
            Data.LastTeamId = teamId;
            LastStartResumed = true;
            Commit();
            return e;
        }

        /// <summary>Changes the grace delay (clamped). Returns false if it is unchanged. Does not save.</summary>
        public bool SetGraceSeconds(int seconds)
        {
            seconds = Math.Clamp(seconds, 0, AppSettings.MaxGraceSeconds);
            if (seconds == Data.Settings.GraceSeconds) return false;
            Data.Settings.GraceSeconds = seconds;
            return true;
        }

        public TimeEntry Stop() => Stop(out _);

        /// <summary>Stops the running entry. If it lasted less than Settings.MinEntrySeconds it is deleted and discarded = true.</summary>
        public TimeEntry Stop(out bool discarded)
        {
            discarded = false;
            var r = Running;
            if (r == null) return null;
            r.End = WholeSecond(DateTime.Now);
            r.Updated = Stamp();
            if ((r.End.Value - r.Start).TotalSeconds < Data.Settings.MinEntrySeconds)
            {
                Bury(r); // it may already be on the server, as a running timer
                ListOf(r)?.Remove(r);
                discarded = true;
            }
            lastStopped = new StoppedEntry
            {
                Id = r.Id, ProjectId = r.ProjectId, TeamId = r.TeamId, Note = r.Note,
                Start = r.Start, End = r.End.Value, Discarded = discarded, At = DateTime.Now,
            };
            Commit();
            return r;
        }

        /// <summary>Times are stored to the whole second, as they are shown: otherwise 12:30:23.9 → 12:30:24
        /// would show as 0 s.</summary>
        public static DateTime WholeSecond(DateTime t) => t.AddTicks(-(t.Ticks % TimeSpan.TicksPerSecond));

        /// <summary>Changes the start, end and comment of an entry (end = null keeps a running timer running).
        /// Times are cut to the whole second. Returns null when saved (or nothing changed), else the message to show.
        /// Times only checked when changed to the second: not in the future, end after start, at least the minimum
        /// entry length (refused, never deleted), no overlap with another entry (compared to the second too).</summary>
        public string UpdateEntry(string id, DateTime start, DateTime? end, string note)
        {
            var e = FindEntry(id);
            if (e == null) return null;
            if (!CanTrackIn(e.TeamId)) return Loc.T("TeamReadOnly");
            if (e.End != null && end == null) end = e.End; // stopped elsewhere meanwhile: keep it stopped
            start = WholeSecond(start);
            end = end == null ? (DateTime?)null : WholeSecond(end.Value);
            note = TimeEntry.CleanNote(note);
            bool stored = start != e.Start || end != e.End; // also true for older times with milliseconds
            if (!stored && note == e.Note) return null;

            bool timesChanged = start != WholeSecond(e.Start) || end != (e.End == null ? (DateTime?)null : WholeSecond(e.End.Value));
            if (timesChanged)
            {
                var now = DateTime.Now;
                if (start > now || end > now) return Loc.T("EditInFuture");
                if (end != null && end <= start) return Loc.T("EditEndBeforeStart");
                int min = Data.Settings.MinEntrySeconds;
                if (end != null && (end.Value - start).TotalSeconds < min) return Loc.F("EditTooShortFmt", min);
                var stop = end ?? now;
                var clash = AllMine
                    .Where(o => o != e && WholeSecond(o.Start) < stop && WholeSecond(o.End ?? now) > start)
                    .OrderBy(o => o.Start)
                    .FirstOrDefault();
                if (clash != null)
                    return Loc.F("EditOverlapFmt", FullName(ProjectOf(clash)) ?? "?",
                        clash.Start.ToString("ddd dd MMM HH:mm:ss", Loc.Culture),
                        clash.End?.ToString("HH:mm:ss") ?? Loc.T("RunningShort"));
            }

            e.Start = start;
            e.End = end;
            e.Note = note;
            e.Updated = Stamp();
            if (lastStopped?.Id == e.Id) lastStopped = null; // edited by hand: no grace resume on top of it
            Commit();
            return null;
        }

        public void DeleteEntry(string id)
        {
            var e = FindEntry(id);
            if (e == null || !CanTrackIn(e.TeamId)) return;
            Bury(e);
            ListOf(e)?.Remove(e);
            if (lastStopped?.Id == e.Id) lastStopped = null;
            Commit();
        }

        // ------------------------------------------------------------ hourly rates and amounts
        // Same rules as the website (see the API's README, "Taux horaire"):
        // - a folder may have a rate: its projects without a rate of their own take it;
        // - a project's own rate wins; Money.None = no amount, even in a folder with a rate;
        // - currency: the project's, else its folder's, else the account's;
        // - an entry without its own copy follows its project's current rate; when that rate changes or goes
        //   away (its own, its folder's, a move, the account currency), the entries without a copy get the old
        //   one first, so the hours already tracked keep their value. A project without rate shows nothing.

        public bool ShowAmounts => !Data.Settings.HideAmounts;

        static bool HasRate(Project p) => p != null && Money.IsKind(p.RateKind) && p.Rate != null;

        /// <summary>Current rate of a project (its own, else its folder's) or of a folder; null = none.</summary>
        public RateInfo ProjectRate(Project p)
        {
            if (p == null) return null;
            string Cur(string code, string fallback) => Money.IsCurrency(code) ? code : fallback;
            if (p.IsFolder)
                return HasRate(p) ? new RateInfo { Kind = p.RateKind, Cents = Money.Cents(p.Rate.Value), Currency = Cur(p.Currency, Data.Settings.Currency) } : null;
            if (p.RateKind == Money.None) return null;
            var folder = Find(p.ParentId);
            if (folder != null && !folder.IsFolder) folder = null;
            var folderCurrency = Cur(folder?.Currency, Data.Settings.Currency);
            if (HasRate(p))
                return new RateInfo { Kind = p.RateKind, Cents = Money.Cents(p.Rate.Value), Currency = Cur(p.Currency, folderCurrency) };
            if (!HasRate(folder)) return null;
            return new RateInfo { Kind = folder.RateKind, Cents = Money.Cents(folder.Rate.Value), Currency = folderCurrency, From = folder.Id };
        }

        /// <summary>Runs a change to projects or settings, then gives the entries of every project whose rate
        /// changed or went away a copy of the old one (their past hours keep their value). Does not save.</summary>
        void FreezeAround(Action change)
        {
            var before = Data.Projects.Where(p => !p.IsFolder)
                .Select(p => (p.Id, Rate: ProjectRate(p))).Where(x => x.Rate != null).ToList();
            change();
            var stamp = Stamp();
            foreach (var (id, rate) in before)
            {
                var p = Find(id);
                if (p == null) continue; // deleted, with its entries
                var after = ProjectRate(p);
                if (after == null || !after.SameAs(rate)) Freeze(id, rate, stamp);
            }
        }

        /// <summary>Rate an entry is valued at: its own copy, else its project's; null when the project has no rate.</summary>
        public RateInfo EntryRate(TimeEntry e)
        {
            var current = e.TeamId == null ? ProjectRate(Find(e.ProjectId)) : TeamProjectRate(ProjectOf(e));
            if (current == null) return null;
            if (Money.IsKind(e.RateKind) && e.Rate != null && Money.IsCurrency(e.Currency))
                return new RateInfo { Kind = e.RateKind, Cents = Money.Cents(e.Rate.Value), Currency = e.Currency };
            return current;
        }

        /// <summary>Amount of an entry for a duration (cents, negative for a cost), or null without rate.</summary>
        public (long Cents, string Currency)? EntryValue(TimeEntry e, TimeSpan duration)
        {
            var r = EntryRate(e);
            return r == null ? null : (Money.Value(r, duration), r.Currency);
        }

        /// <summary>Amount of all the entries of a project (of all its projects for a folder), per currency.</summary>
        public Dictionary<string, long> ValueFor(string id)
        {
            var ids = IdsUnder(id);
            var totals = new Dictionary<string, long>();
            foreach (var e in Data.Entries)
            {
                if (!ids.Contains(e.ProjectId)) continue;
                var v = EntryValue(e, (e.End ?? DateTime.Now) - e.Start);
                if (v != null) Money.Add(totals, v.Value.Currency, v.Value.Cents);
            }
            return totals;
        }

        /// <summary>Amount of the time inside [from, to) (running entries up to now), per currency.</summary>
        public Dictionary<string, long> ValueIn(DateTime from, DateTime to, DateTime now, Func<TimeEntry, bool> filter = null,
            IEnumerable<TimeEntry> source = null)
        {
            var totals = new Dictionary<string, long>();
            foreach (var e in source ?? Data.Entries)
            {
                if (filter != null && !filter(e)) continue;
                var start = e.Start > from ? e.Start : from;
                var end = e.End ?? now;
                if (end > to) end = to;
                if (end <= start) continue;
                var v = EntryValue(e, end - start);
                if (v != null) Money.Add(totals, v.Value.Currency, v.Value.Cents);
            }
            return totals;
        }

        /// <summary>Gives the entries of a project that follow its rate a copy of `rate`. Returns how many.</summary>
        int Freeze(string projectId, RateInfo rate, DateTime stamp)
        {
            int n = 0;
            foreach (var e in Data.Entries.Where(x => x.ProjectId == projectId && !Money.IsKind(x.RateKind)))
            {
                e.RateKind = rate.Kind;
                e.Rate = rate.Cents / 100m;
                e.Currency = rate.Currency;
                e.Updated = stamp;
                n++;
            }
            return n;
        }

        /// <summary>Sets (kind = null: removes) a project's hourly rate. currency null = the account's.
        /// The hours already tracked keep the old rate.</summary>
        /// <summary>Sets the hourly rate of a project or folder. kind: Money.Income / Money.Cost with a rate,
        /// Money.None (projects: no amount, even in a folder with a rate), or null (none of its own: a project takes
        /// its folder's). currency null = the folder's / account's. The hours already tracked keep their value,
        /// also those of a folder's projects.</summary>
        public void SetProjectRate(string id, string kind, decimal? rate, string currency)
        {
            var p = Find(id);
            if (p == null) return;
            if (kind == Money.None && !p.IsFolder) { rate = null; currency = null; }
            else if (!Money.IsKind(kind) || rate == null || rate < 0 || rate > Money.RateMax) { kind = null; rate = null; currency = null; }
            else
            {
                rate = Math.Round(rate.Value, 2, MidpointRounding.AwayFromZero);
                if (!Money.IsCurrency(currency)) currency = null;
            }
            if (p.RateKind == kind && p.Rate == rate && p.Currency == currency) return;
            FreezeAround(() =>
            {
                p.RateKind = kind;
                p.Rate = rate;
                p.Currency = currency;
                p.Updated = Stamp();
            });
            Commit();
        }

        /// <summary>Changes the default currency (synced setting). The projects without their own currency change
        /// with it, so their entries keep the old one. Returns false if unchanged. Saves and raises DataChanged.</summary>
        public bool SetCurrency(string code)
        {
            if (!Money.IsCurrency(code) || code == Data.Settings.Currency) return false;
            FreezeAround(() =>
            {
                Data.Settings.Currency = code;
                Data.Settings.MinEntryUpdated = Stamp();
            });
            Commit();
            return true;
        }

        /// <summary>Changes the away detection delay in minutes (synced setting, clamped). Returns false if unchanged.
        /// Saves; the caller schedules a sync.</summary>
        public bool SetIdleMinutes(int minutes)
        {
            minutes = Math.Clamp(minutes, 0, AppSettings.MaxIdleMinutes);
            if (minutes == Data.Settings.IdleMinutes) return false;
            Data.Settings.IdleMinutes = minutes;
            Data.Settings.MinEntryUpdated = Stamp();
            Save();
            return true;
        }

        /// <summary>Takes the time away out of the running entry: it ends at <paramref name="awayFrom"/>; with
        /// <paramref name="resumeAt"/>, a new entry on the same project (same comment) starts then, else the timer stays
        /// stopped. Nothing happens if that entry is no longer the running one (stopped elsewhere meanwhile) or its
        /// team is read-only. An entry left shorter than the minimum length is deleted, like on a normal stop.
        /// Saves and raises DataChanged.</summary>
        public bool RemoveAway(string entryId, DateTime awayFrom, DateTime? resumeAt)
        {
            var r = Running;
            if (r == null || r.Id != entryId || !CanTrackIn(r.TeamId)) return false;
            var list = ListOf(r);
            if (list == null) return false;
            awayFrom = WholeSecond(awayFrom);
            if (awayFrom < r.Start) awayFrom = r.Start;
            if (awayFrom > DateTime.Now) return false;
            r.End = awayFrom;
            r.Updated = Stamp();
            if ((r.End.Value - r.Start).TotalSeconds < Data.Settings.MinEntrySeconds)
            {
                Bury(r);
                list.Remove(r);
            }
            if (resumeAt != null)
            {
                list.Add(new TimeEntry
                {
                    Id = Guid.NewGuid().ToString("N"), ProjectId = r.ProjectId, TeamId = r.TeamId, Note = r.Note,
                    Start = WholeSecond(resumeAt.Value < awayFrom ? awayFrom : resumeAt.Value), Updated = Stamp(),
                });
            }
            lastStopped = null; // the grace delay is for a stop by mistake, not for this
            Commit();
            return true;
        }

        /// <summary>Hides or shows the amounts (synced setting). Returns false if unchanged. Saves and raises DataChanged.</summary>
        public bool SetHideAmounts(bool hide)
        {
            if (hide == Data.Settings.HideAmounts) return false;
            Data.Settings.HideAmounts = hide;
            Data.Settings.MinEntryUpdated = Stamp();
            Commit();
            return true;
        }
    }

    public static class Fmt
    {
        public static string Clock(TimeSpan t) =>
            $"{(int)t.TotalHours:00}:{t.Minutes:00}:{t.Seconds:00}";

        public static string Long(TimeSpan t)
        {
            if (t.TotalHours >= 1) return $"{(int)t.TotalHours} h {t.Minutes:00} min";
            if (t.TotalMinutes >= 1) return $"{t.Minutes} min {t.Seconds:00} s";
            return $"{t.Seconds} s";
        }

        public static string Short(TimeSpan t)
        {
            if (t.TotalHours >= 1) return $"{(int)t.TotalHours} h {t.Minutes:00}";
            if (t.TotalMinutes < 1 && t.Seconds > 0) return $"{t.Seconds} s";
            return $"{t.Minutes} min";
        }
    }
}
