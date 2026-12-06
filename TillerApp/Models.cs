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
        public DateTime Created { get; set; }
    }

    public class TimeEntry
    {
        public string Id { get; set; }
        public string ProjectId { get; set; }
        public DateTime Start { get; set; }
        public DateTime? End { get; set; }
    }

    public class StoreData
    {
        public List<Project> Projects { get; set; } = new List<Project>();
        public List<TimeEntry> Entries { get; set; } = new List<TimeEntry>();
        public string LastProjectId { get; set; }
        public string Language { get; set; } = "en";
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

        public Project AddProject(string name)
        {
            var p = new Project { Id = Guid.NewGuid().ToString("N"), Name = name, Created = DateTime.Now };
            Data.Projects.Add(p);
            Save();
            return p;
        }

        public void Rename(string id, string name)
        {
            var p = Find(id);
            if (p == null) return;
            p.Name = name;
            Save();
        }

        public void DeleteProject(string id)
        {
            Data.Projects.RemoveAll(p => p.Id == id);
            Data.Entries.RemoveAll(e => e.ProjectId == id);
            if (Data.LastProjectId == id) Data.LastProjectId = null;
            Save();
        }

        public List<TimeEntry> EntriesFor(string id) =>
            Data.Entries.Where(e => e.ProjectId == id).OrderByDescending(e => e.Start).ToList();

        public TimeSpan TotalFor(string id)
        {
            var t = TimeSpan.Zero;
            foreach (var e in Data.Entries)
                if (e.ProjectId == id) t += (e.End ?? DateTime.Now) - e.Start;
            return t;
        }

        public TimeEntry Start(string projectId)
        {
            if (Running != null) Stop();
            var e = new TimeEntry { Id = Guid.NewGuid().ToString("N"), ProjectId = projectId, Start = DateTime.Now };
            Data.Entries.Add(e);
            Data.LastProjectId = projectId;
            Save();
            return e;
        }

        public TimeEntry Stop()
        {
            var r = Running;
            if (r == null) return null;
            r.End = DateTime.Now;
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
            return $"{t.Minutes} min";
        }
    }
}
