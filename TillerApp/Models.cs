using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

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
    }

    /// <summary>Settings adjustable from the Tiller itself (dial > Settings).</summary>
    public class AppSettings
    {
        public const int MinStepsPerTurn = 4, MaxStepsPerTurn = 20;
        public const int MaxMinEntrySeconds = 60;

        /// <summary>Rotation sensitivity: how many dial entries one full turn goes through.</summary>
        public int StepsPerTurn { get; set; } = 10;
        /// <summary>Entries shorter than this are discarded when the timer stops (0 = keep all).</summary>
        public int MinEntrySeconds { get; set; } = 5;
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
    }

    /// <summary>Local data, stored as JSON in %APPDATA%\TillerNova\data.json</summary>
    public class Store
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
            // projects created before colours existed get one from the palette
            for (int i = 0; i < s.Data.Projects.Count; i++)
                if (string.IsNullOrEmpty(s.Data.Projects[i].Color))
                    s.Data.Projects[i].Color = Palette.Colors[i % Palette.Colors.Length];
            // folders: one level only, and a project's parent must be an existing folder
            var folderIds = new HashSet<string>(s.Data.Projects.Where(p => p.IsFolder).Select(p => p.Id));
            foreach (var p in s.Data.Projects)
                if (p.IsFolder || (p.ParentId != null && !folderIds.Contains(p.ParentId))) p.ParentId = null;
            if (s.Data.LastProjectId != null && folderIds.Contains(s.Data.LastProjectId)) s.Data.LastProjectId = null;
            var st = s.Data.Settings;
            st.StepsPerTurn = Math.Clamp(st.StepsPerTurn, AppSettings.MinStepsPerTurn, AppSettings.MaxStepsPerTurn);
            st.MinEntrySeconds = Math.Clamp(st.MinEntrySeconds, 0, AppSettings.MaxMinEntrySeconds);
            return s;
        }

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

        public List<Project> TopLevel => Data.Projects.Where(p => p.ParentId == null).ToList();

        public List<Project> ChildrenOf(string folderId) =>
            folderId == null ? new List<Project>() : Data.Projects.Where(p => p.ParentId == folderId).ToList();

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
            p.ParentId = folderId;
            Save();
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
                ParentId = !isFolder && parentId != null && IsFolder(parentId) ? parentId : null
            };
            Data.Projects.Add(p);
            Save();
            return p;
        }

        public void UpdateProject(string id, string name, string color)
        {
            var p = Find(id);
            if (p == null) return;
            p.Name = name;
            if (!string.IsNullOrEmpty(color)) p.Color = color;
            Save();
        }

        /// <summary>Deletes a project and its entries. Deleting a folder moves its projects back to the top level.</summary>
        public void DeleteProject(string id)
        {
            foreach (var c in ChildrenOf(id)) c.ParentId = null;
            Data.Projects.RemoveAll(p => p.Id == id);
            Data.Entries.RemoveAll(e => e.ProjectId == id);
            if (Data.LastProjectId == id) Data.LastProjectId = null;
            Save();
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
            var e = new TimeEntry { Id = Guid.NewGuid().ToString("N"), ProjectId = projectId, Start = DateTime.Now };
            Data.Entries.Add(e);
            Data.LastProjectId = projectId;
            Save();
            return e;
        }

        public TimeEntry Stop() => Stop(out _);

        /// <summary>Stops the running entry. If it lasted less than Settings.MinEntrySeconds it is deleted and discarded = true.</summary>
        public TimeEntry Stop(out bool discarded)
        {
            discarded = false;
            var r = Running;
            if (r == null) return null;
            r.End = DateTime.Now;
            if ((r.End.Value - r.Start).TotalSeconds < Data.Settings.MinEntrySeconds)
            {
                Data.Entries.Remove(r);
                discarded = true;
            }
            Save();
            return r;
        }

        public void DeleteEntry(string id)
        {
            Data.Entries.RemoveAll(e => e.Id == id);
            Save();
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
