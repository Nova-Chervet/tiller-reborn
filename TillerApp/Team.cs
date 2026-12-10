using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Serialization;

namespace TillerApp
{
    // Teams (see the API's team.py and sync.py): a leader and up to 3 members share folders and projects.
    // Only the leader changes them (on the website); everyone tracks their own time on them. A member sees
    // only their own time and no team amounts (their own private rate instead); the leader sees everyone's.
    // Here: team records live apart from the personal ones (StoreData.Teams), so the personal pages never
    // mix them; the timer, the Today list and the Tiller dial show both. Signed out = no teams.

    // ============================================================ wire format

    public class SyncTeamMember
    {
        public long Id { get; set; }
        public string Name { get; set; }
        public string Role { get; set; }
    }

    public class SyncMyRate
    {
        public decimal? Rate { get; set; }
        public string Currency { get; set; }
    }

    public class SyncTeam
    {
        public int Id { get; set; }
        public string Name { get; set; }
        /// <summary>"leader" | "member".</summary>
        public string Role { get; set; }
        /// <summary>The Team plan is no longer paid: nothing can be changed.</summary>
        public bool ReadOnly { get; set; }
        public List<SyncTeamMember> Members { get; set; }
        /// <summary>Leader only: currency of the team's rates.</summary>
        public string Currency { get; set; }
        /// <summary>Member only: their own rates ("" = all the team's projects, else a project id).</summary>
        public Dictionary<string, SyncMyRate> MyRates { get; set; }
        public long Cursor { get; set; }
        public bool More { get; set; }
        public List<SyncProject> Projects { get; set; }
        public List<SyncEntry> Entries { get; set; }
    }

    // ============================================================ stored here

    public class TeamMember
    {
        public long Id { get; set; }
        public string Name { get; set; }
        public string Role { get; set; }
    }

    public class TeamSpace
    {
        public int Id { get; set; }
        public string Name { get; set; }
        public string Role { get; set; }
        public bool ReadOnly { get; set; }
        public string Currency { get; set; }
        public List<TeamMember> Members { get; set; } = new List<TeamMember>();
        public Dictionary<string, SyncMyRate> MyRates { get; set; } = new Dictionary<string, SyncMyRate>();
        /// <summary>Last change number of this team received from the server.</summary>
        public long Cursor { get; set; }
        public List<Project> Projects { get; set; } = new List<Project>();
        /// <summary>My entries (UserId null) and, for the leader, the members' (UserId set).</summary>
        public List<TimeEntry> Entries { get; set; } = new List<TimeEntry>();

        [JsonIgnore] public bool IsLeader => Role == "leader";
        [JsonIgnore] public IEnumerable<TimeEntry> Mine => Entries.Where(e => e.UserId == null);
    }

    public partial class Store
    {
        /// <summary>After loading data.json.</summary>
        void LoadTeams()
        {
            if (Data.Teams == null) Data.Teams = new List<TeamSpace>();
            if (!Data.Sync.SignedIn) ForgetTeams(); // e.g. token not readable on this PC / Windows user
            foreach (var t in Data.Teams)
            {
                if (t.Projects == null) t.Projects = new List<Project>();
                if (t.Entries == null) t.Entries = new List<TimeEntry>();
                if (t.Members == null) t.Members = new List<TeamMember>();
                if (t.MyRates == null) t.MyRates = new Dictionary<string, SyncMyRate>();
                foreach (var p in t.Projects) p.TeamId = t.Id;
                foreach (var e in t.Entries) e.TeamId = t.Id;
            }
        }

        /// <summary>Drops every team (signed out, other account). Does not save.</summary>
        void ForgetTeams()
        {
            Data.Teams.Clear();
            Data.Tombstones.RemoveAll(t => t.TeamId != null);
            Data.Sync.TeamsPushedUntil = null;
            Data.Sync.PersonalAccess = true;
            if (Data.LastTeamId != null)
            {
                Data.LastTeamId = null;
                Data.LastProjectId = null;
            }
        }

        // ------------------------------------------------------------ finding things

        public List<TeamSpace> Teams => Data.Teams;

        public TeamSpace Team(int? id) => id == null ? null : Data.Teams.FirstOrDefault(t => t.Id == id);

        /// <summary>My entries: personal and on team projects.</summary>
        public IEnumerable<TimeEntry> AllMine => Data.Entries.Concat(Data.Teams.SelectMany(t => t.Mine));

        /// <summary>A project of a space (teamId null = personal).</summary>
        public Project FindIn(int? teamId, string id)
        {
            if (id == null) return null;
            if (teamId == null) return Find(id);
            return Team(teamId)?.Projects.FirstOrDefault(p => p.Id == id);
        }

        public Project ProjectOf(TimeEntry e) => e == null ? null : FindIn(e.TeamId, e.ProjectId);

        /// <summary>One of my entries (personal or team) by id.</summary>
        public TimeEntry FindEntry(string id) => id == null ? null : AllMine.FirstOrDefault(e => e.Id == id);

        List<TimeEntry> ListOf(TimeEntry e) => e.TeamId == null ? Data.Entries : Team(e.TeamId)?.Entries;

        /// <summary>Can a timer run / an entry change in this space? (A read-only team: no.)</summary>
        public bool CanTrackIn(int? teamId) => teamId == null || Team(teamId)?.ReadOnly == false;

        public List<Project> TeamTopLevel(TeamSpace t) => InOrder(t.Projects.Where(p => p.ParentId == null));

        public List<Project> ChildrenIn(int? teamId, string folderId)
        {
            if (teamId == null) return ChildrenOf(folderId);
            var t = Team(teamId);
            return t == null || folderId == null ? new List<Project>() : InOrder(t.Projects.Where(p => p.ParentId == folderId));
        }

        /// <summary>Display order of a team: top-level items, each folder followed by its projects.</summary>
        public List<Project> TeamOrdered(TeamSpace t)
        {
            var list = new List<Project>();
            foreach (var p in TeamTopLevel(t))
            {
                list.Add(p);
                if (p.IsFolder) list.AddRange(ChildrenIn(t.Id, p.Id));
            }
            return list;
        }

        public IEnumerable<Project> TeamTrackable(TeamSpace t) => TeamOrdered(t).Where(p => !p.IsFolder);

        // ------------------------------------------------------------ timer

        /// <summary>Starts my timer on a team project (stops the running one, in whichever space it is).</summary>
        public TimeEntry StartTeam(int teamId, string projectId)
        {
            var t = Team(teamId);
            var p = FindIn(teamId, projectId);
            if (t == null || t.ReadOnly || p == null || p.IsFolder) return null;
            if (Running != null) Stop();
            var resumed = Resume(projectId, teamId);
            if (resumed != null) return resumed;
            var e = new TimeEntry
            {
                Id = Guid.NewGuid().ToString("N"), ProjectId = projectId, Start = WholeSecond(DateTime.Now),
                Updated = Stamp(), TeamId = teamId,
            };
            t.Entries.Add(e);
            Data.LastProjectId = projectId;
            Data.LastTeamId = teamId;
            Commit();
            return e;
        }

        // ------------------------------------------------------------ amounts

        /// <summary>Rate of a team project for me: the leader sees the team's (same rules as the personal ones,
        /// team currency); a member only their own private rate (the project's, else the team-wide one).</summary>
        public RateInfo TeamProjectRate(Project p)
        {
            var t = Team(p?.TeamId);
            if (t == null || p.IsFolder) return null;
            if (!t.IsLeader)
            {
                if (!t.MyRates.TryGetValue(p.Id, out var mine) && !t.MyRates.TryGetValue("", out mine)) return null;
                if (mine?.Rate == null || !Money.IsCurrency(mine.Currency)) return null;
                return new RateInfo { Kind = Money.Income, Cents = Money.Cents(mine.Rate.Value), Currency = mine.Currency };
            }
            if (p.RateKind == Money.None) return null;
            var teamCurrency = Money.IsCurrency(t.Currency) ? t.Currency : Data.Settings.Currency;
            var folder = FindIn(t.Id, p.ParentId);
            if (folder != null && !folder.IsFolder) folder = null;
            var folderCurrency = Money.IsCurrency(folder?.Currency) ? folder.Currency : teamCurrency;
            if (HasRate(p))
                return new RateInfo { Kind = p.RateKind, Cents = Money.Cents(p.Rate.Value), Currency = Money.IsCurrency(p.Currency) ? p.Currency : folderCurrency };
            if (!HasRate(folder)) return null;
            return new RateInfo { Kind = folder.RateKind, Cents = Money.Cents(folder.Rate.Value), Currency = folderCurrency, From = folder.Id };
        }

        // ------------------------------------------------------------ sync

        DateTime TeamsPushedUntil => Data.Sync.TeamsPushedUntil ?? DateTime.MinValue;

        bool HasPendingTeamChanges =>
            Data.Tombstones.Any(t => t.TeamId != null)
            || Data.Teams.Any(t => t.Mine.Any(e => (e.Updated ?? DateTime.MaxValue) > TeamsPushedUntil));

        /// <summary>My team entries changed or deleted since the last sync. Never a rate: the server values team time.</summary>
        IEnumerable<SyncEntry> PendingTeamEntries()
        {
            var since = TeamsPushedUntil;
            var list = new List<SyncEntry>();
            foreach (var t in Data.Teams)
                foreach (var e in t.Mine.Where(e => (e.Updated ?? DateTime.MaxValue) > since))
                    list.Add(new SyncEntry
                    {
                        Id = e.Id, ProjectId = e.ProjectId, Start = SyncClient.ToWire(e.Start), End = SyncClient.ToWire(e.End),
                        Note = e.Note ?? "", Updated = SyncClient.ToWire(e.Updated), TeamId = t.Id,
                    });
            foreach (var x in Data.Tombstones.Where(x => x.TeamId != null && !x.IsProject && x.Start != null && Team(x.TeamId) != null))
                list.Add(new SyncEntry
                {
                    Id = x.Id, ProjectId = x.ProjectId, Start = SyncClient.ToWire(x.Start), End = SyncClient.ToWire(x.End),
                    Updated = SyncClient.ToWire(x.Updated), Deleted = true, TeamId = x.TeamId,
                });
            return list;
        }

        /// <summary>For the sync request: the last cursor received for each team.</summary>
        public Dictionary<string, long> TeamCursors() =>
            Data.Teams.ToDictionary(t => t.Id.ToString(CultureInfo.InvariantCulture), t => t.Cursor);

        bool teamResync;

        /// <summary>True once after a team must be received again from the start (the leader role changed hands).</summary>
        public bool TakeTeamResync()
        {
            bool r = teamResync;
            teamResync = false;
            return r;
        }

        /// <summary>Applies the teams of a sync answer (null = server without teams: nothing to do).
        /// A team that is not listed any more (left, removed, deleted) is forgotten.</summary>
        bool ApplyTeams(List<SyncTeam> teams)
        {
            if (teams == null) return false;
            bool changed = false;
            var seen = new HashSet<int>();
            foreach (var rt in teams)
            {
                if (rt == null) continue;
                seen.Add(rt.Id);
                var t = Team(rt.Id);
                if (t == null)
                {
                    t = new TeamSpace { Id = rt.Id, Role = rt.Role };
                    Data.Teams.Add(t);
                    changed = true;
                }
                else if (t.Role != rt.Role)
                {
                    // leader role handed over: what this PC may see changes (others' time, amounts), so the team
                    // is received again; my entries not sent yet stay and are sent
                    var pushed = TeamsPushedUntil;
                    t.Entries.RemoveAll(e => e.UserId != null || (e.Updated ?? DateTime.MaxValue) <= pushed);
                    foreach (var e in t.Entries) { e.RateKind = null; e.Rate = null; e.Currency = null; }
                    t.Projects.Clear();
                    t.Cursor = 0;
                    TakeInfo(t, rt);
                    teamResync = true;
                    changed = true;
                    continue;
                }
                changed |= TakeInfo(t, rt);
                changed |= ApplyTeamProjects(t, rt.Projects);
                changed |= ApplyTeamEntries(t, rt);
                t.Cursor = rt.Cursor;
            }
            foreach (var gone in Data.Teams.Where(t => !seen.Contains(t.Id)).ToList())
            {
                Data.Teams.Remove(gone);
                Data.Tombstones.RemoveAll(x => x.TeamId == gone.Id);
                if (Data.LastTeamId == gone.Id)
                {
                    Data.LastTeamId = null;
                    Data.LastProjectId = null;
                }
                changed = true;
            }
            return changed;
        }

        /// <summary>Name, role, members, rates. True if something shown changed.</summary>
        static bool TakeInfo(TeamSpace t, SyncTeam rt)
        {
            string Sig(TeamSpace x) => x.Name + "|" + x.Role + "|" + x.ReadOnly + "|" + x.Currency + "|"
                + string.Join(",", x.MyRates.OrderBy(k => k.Key, StringComparer.Ordinal).Select(k => k.Key + "=" + k.Value?.Rate + k.Value?.Currency));
            var before = Sig(t);
            t.Name = rt.Name ?? "";
            t.Role = rt.Role;
            t.ReadOnly = rt.ReadOnly;
            t.Currency = Money.IsCurrency(rt.Currency) ? rt.Currency : null;
            t.Members = (rt.Members ?? new List<SyncTeamMember>())
                .Select(m => new TeamMember { Id = m.Id, Name = m.Name, Role = m.Role }).ToList();
            t.MyRates = rt.MyRates ?? new Dictionary<string, SyncMyRate>();
            return Sig(t) != before;
        }

        bool ApplyTeamProjects(TeamSpace t, List<SyncProject> projects)
        {
            bool changed = false;
            foreach (var rp in projects ?? new List<SyncProject>())
            {
                if (string.IsNullOrEmpty(rp.Id)) continue;
                var updated = SyncClient.FromWire(rp.Updated) ?? DateTime.MinValue;
                var local = t.Projects.FirstOrDefault(p => p.Id == rp.Id);
                if (local != null && local.Updated >= updated) continue;
                if (rp.Deleted)
                {
                    if (local == null) continue;
                    foreach (var c in t.Projects.Where(c => c.ParentId == local.Id)) c.ParentId = null;
                    t.Projects.Remove(local);
                    t.Entries.RemoveAll(e => e.ProjectId == local.Id); // the server deletes everyone's time with it
                    if (Data.LastTeamId == t.Id && Data.LastProjectId == local.Id)
                    {
                        Data.LastTeamId = null;
                        Data.LastProjectId = null;
                    }
                    changed = true;
                    continue;
                }
                if (local == null)
                {
                    local = new Project { Id = rp.Id, TeamId = t.Id, Created = DateTime.Now };
                    t.Projects.Add(local);
                }
                local.Name = rp.Name ?? "";
                local.Color = string.IsNullOrEmpty(rp.Color) ? Palette.Colors[0] : rp.Color;
                local.IsFolder = rp.IsFolder;
                local.ParentId = rp.IsFolder ? null : rp.ParentId;
                local.Position = rp.Position;
                bool rated = Money.IsKind(rp.RateKind) && rp.Rate != null; // the leader only: members get none
                local.RateKind = rated ? rp.RateKind : (!rp.IsFolder && rp.RateKind == Money.None ? Money.None : null);
                local.Rate = rated ? rp.Rate : null;
                local.Currency = rated && Money.IsCurrency(rp.Currency) ? rp.Currency : null;
                local.Created = SyncClient.FromWire(rp.Created)?.ToLocalTime() ?? local.Created;
                local.Updated = updated;
                changed = true;
            }
            return changed;
        }

        bool ApplyTeamEntries(TeamSpace t, SyncTeam rt)
        {
            bool changed = false;
            long? leaderId = rt.Members?.FirstOrDefault(m => m.Role == "leader")?.Id;
            var index = new Dictionary<(long, string), TimeEntry>();
            foreach (var e in t.Entries) index[(e.UserId ?? 0, e.Id)] = e;
            var tombs = new Dictionary<string, Tombstone>();
            foreach (var x in Data.Tombstones) if (x.TeamId == t.Id && !x.IsProject) tombs[x.Id] = x;

            foreach (var re in rt.Entries ?? new List<SyncEntry>())
            {
                if (string.IsNullOrEmpty(re.Id)) continue;
                // the leader gets everyone's time: someone else's is marked with its user, mine stays null
                long? owner = t.IsLeader && re.UserId != null && re.UserId != leaderId ? re.UserId : null;
                var key = (owner ?? 0, re.Id);
                var updated = SyncClient.FromWire(re.Updated) ?? DateTime.MinValue;
                index.TryGetValue(key, out var local);
                Tombstone tomb = null;
                if (owner == null) tombs.TryGetValue(re.Id, out tomb);
                var mine = local?.Updated ?? tomb?.Updated;
                if (mine != null && mine >= updated) continue;

                if (tomb != null) Data.Tombstones.Remove(tomb);
                if (re.Deleted)
                {
                    if (local != null)
                    {
                        t.Entries.Remove(local);
                        index.Remove(key);
                        changed = true;
                    }
                    continue;
                }
                var start = SyncClient.FromWire(re.Start);
                if (start == null) continue;
                if (local == null)
                {
                    local = new TimeEntry { Id = re.Id, TeamId = t.Id, UserId = owner };
                    t.Entries.Add(local);
                    index[key] = local;
                }
                local.ProjectId = re.ProjectId;
                local.Start = start.Value.ToLocalTime();
                local.End = SyncClient.FromWire(re.End)?.ToLocalTime();
                local.Note = TimeEntry.CleanNote(re.Note);
                bool frozen = t.IsLeader && Money.IsKind(re.RateKind) && re.Rate != null && Money.IsCurrency(re.Currency);
                local.RateKind = frozen ? re.RateKind : null;
                local.Rate = frozen ? re.Rate : null;
                local.Currency = frozen ? re.Currency : null;
                local.FormerMember = re.FormerMember;
                local.Updated = updated;
                changed = true;
            }
            return changed;
        }
    }
}
