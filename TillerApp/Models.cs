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
        /// <summary>UTC time of the last change, for sync ("last change wins").</summary>
        public DateTime? Updated { get; set; }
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
        /// <summary>UTC time of the last change, for sync ("last change wins").</summary>
        public DateTime? Updated { get; set; }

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

        /// <summary>Rotation sensitivity: how many dial entries one full turn goes through.</summary>
        public int StepsPerTurn { get; set; } = 10;
        /// <summary>Tap sensitivity: a contact shorter than this (ms) is a brush, not a tap.</summary>
        public int TapMinMs { get; set; } = 100;
        /// <summary>Entries shorter than this are discarded when the timer stops (0 = keep all).
        /// Synced with the account: the website uses the same value.</summary>
        public int MinEntrySeconds { get; set; } = 5;
        /// <summary>UTC time MinEntrySeconds was last changed (here or, through sync, elsewhere); null = never.</summary>
        public DateTime? MinEntryUpdated { get; set; }
        /// <summary>Look for new versions on GitHub at startup and every few hours.</summary>
        public bool CheckUpdates { get; set; } = true;
    }

    public class StoreData
    {
        public List<Project> Projects { get; set; } = new List<Project>();
        public List<TimeEntry> Entries { get; set; } = new List<TimeEntry>();
        public string LastProjectId { get; set; }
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
            Data.Tombstones.Add(new Tombstone { Id = e.Id, Updated = Stamp(), ProjectId = e.ProjectId, Start = e.Start, End = e.End });

        public void Save()
        {
            Directory.CreateDirectory(Dir);
            var tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(Data, Opts));
            File.Move(tmp, FilePath, true);
        }

        public Project Find(string id) =>
            id == null ? null : Data.Projects.FirstOrDefault(p => p.Id == id);

        public TimeEntry Running => Data.Entries.FirstOrDefault(e => e.End == null);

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
                var last = Find(Data.LastProjectId);
                return last != null && !last.IsFolder ? last : Trackable.FirstOrDefault();
            }
        }

        /// <summary>"Folder › Project" for projects in a folder, else the name.</summary>
        public string FullName(Project p)
        {
            if (p == null) return null;
            var parent = Find(p.ParentId);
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
            p.Position = NextPosition(folderId); // last of its new folder
            p.ParentId = folderId;
            p.Updated = Stamp();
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
            int next = NextPosition(null);
            foreach (var c in ChildrenOf(id)) { c.ParentId = null; c.Position = next++; c.Updated = Stamp(); }
            foreach (var gone in Data.Projects.Where(x => x.Id == id)) Bury(gone);
            foreach (var gone in Data.Entries.Where(x => x.ProjectId == id)) Bury(gone);
            Data.Projects.RemoveAll(p => p.Id == id);
            Data.Entries.RemoveAll(e => e.ProjectId == id);
            if (Data.LastProjectId == id) Data.LastProjectId = null;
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
            var e = new TimeEntry { Id = Guid.NewGuid().ToString("N"), ProjectId = projectId, Start = WholeSecond(DateTime.Now), Updated = Stamp() };
            Data.Entries.Add(e);
            Data.LastProjectId = projectId;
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
                Data.Entries.Remove(r);
                discarded = true;
            }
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
            var e = Data.Entries.FirstOrDefault(x => x.Id == id);
            if (e == null) return null;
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
                var clash = Data.Entries
                    .Where(o => o.Id != id && WholeSecond(o.Start) < stop && WholeSecond(o.End ?? now) > start)
                    .OrderBy(o => o.Start)
                    .FirstOrDefault();
                if (clash != null)
                    return Loc.F("EditOverlapFmt", FullName(Find(clash.ProjectId)) ?? "?",
                        clash.Start.ToString("ddd dd MMM HH:mm:ss", Loc.Culture),
                        clash.End?.ToString("HH:mm:ss") ?? Loc.T("RunningShort"));
            }

            e.Start = start;
            e.End = end;
            e.Note = note;
            e.Updated = Stamp();
            Commit();
            return null;
        }

        public void DeleteEntry(string id)
        {
            foreach (var gone in Data.Entries.Where(x => x.Id == id)) Bury(gone);
            Data.Entries.RemoveAll(e => e.Id == id);
            Commit();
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
