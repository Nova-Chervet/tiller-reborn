using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Tasks;

namespace TillerApp
{
    // ============================================================ wire format (same as the API)

    public class SyncProject
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public string Color { get; set; }
        public bool IsFolder { get; set; }
        public string ParentId { get; set; }
        public int Position { get; set; }
        /// <summary>Hourly rate: "income" | "cost" | null, amount, currency (null = the account's). Always sent
        /// (null = no rate): a client that leaves them out (older version) keeps the server's.</summary>
        public string RateKind { get; set; }
        public decimal? Rate { get; set; }
        public string Currency { get; set; }
        public string Created { get; set; }
        public string Updated { get; set; }
        public bool Deleted { get; set; }
        /// <summary>Team record (null = personal: not sent).</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public int? TeamId { get; set; }
    }

    public class SyncEntry
    {
        public string Id { get; set; }
        public string ProjectId { get; set; }
        public string Start { get; set; }
        public string End { get; set; }
        public string Note { get; set; }
        /// <summary>Frozen copy of the rate (see Store.SetProjectRate); null = follows the project.</summary>
        public string RateKind { get; set; }
        public decimal? Rate { get; set; }
        public string Currency { get; set; }
        public string Updated { get; set; }
        public bool Deleted { get; set; }
        /// <summary>Team record (null = personal: not sent).</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public int? TeamId { get; set; }
        /// <summary>Received only: who tracked a team entry (the leader sees everyone's).</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public long? UserId { get; set; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public bool FormerMember { get; set; }
    }

    /// <summary>Account settings shared with the website (last write wins on Updated).</summary>
    public class SyncSettings
    {
        public int MinEntrySeconds { get; set; }
        /// <summary>Default currency of the projects; null from a server older than the rates.</summary>
        public string Currency { get; set; }
        public bool? HideAmounts { get; set; }
        /// <summary>Away detection delay in minutes (0 = off); null from a server older than the setting.</summary>
        public int? IdleMinutes { get; set; }
        public string Updated { get; set; }
    }

    public class SyncRequest
    {
        public long Cursor { get; set; }
        public List<SyncProject> Projects { get; set; } = new List<SyncProject>();
        public List<SyncEntry> Entries { get; set; } = new List<SyncEntry>();
        /// <summary>Only when changed here since the last sync; null is not sent.</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public SyncSettings Settings { get; set; }
        /// <summary>Last cursor received for each team ("team id" -> cursor).</summary>
        public Dictionary<string, long> TeamCursors { get; set; } = new Dictionary<string, long>();
    }

    public class SyncResponse
    {
        public long Cursor { get; set; }
        public bool More { get; set; }
        public List<SyncProject> Projects { get; set; } = new List<SyncProject>();
        public List<SyncEntry> Entries { get; set; } = new List<SyncEntry>();
        public SyncSettings Settings { get; set; }
        /// <summary>The teams of the account (null: server without teams).</summary>
        public List<SyncTeam> Teams { get; set; }
        /// <summary>False = no trial nor subscription: only the teams synced (null: older server = true).</summary>
        public bool? PersonalAccess { get; set; }
    }

    public class AccountInfo
    {
        public string Email { get; set; }
        public string Lang { get; set; }
        public bool HasAccess { get; set; }
        public bool InTrial { get; set; }
        /// <summary>Admin account: always has access, without trial or subscription.</summary>
        public bool IsAdmin { get; set; }
        public string TrialEndsAt { get; set; }
        public SubscriptionInfo Subscription { get; set; }
    }

    public class SubscriptionInfo
    {
        public string Status { get; set; }
        public string CurrentPeriodEnd { get; set; }
        public bool CancelAtPeriodEnd { get; set; }
    }

    class LoginResponse
    {
        public string Token { get; set; }
        public AccountInfo User { get; set; }
    }

    class ErrorResponse
    {
        public string Error { get; set; }
    }

    /// <summary>The API answered with an error: Status = HTTP code, Code = its "error" field.</summary>
    public class ApiException : Exception
    {
        public int Status { get; }
        public string Code { get; }
        /// <summary>How long the server asks to wait (Retry-After header), if it said so.</summary>
        public TimeSpan? RetryAfter { get; init; }

        public ApiException(int status, string code) : base(code)
        {
            Status = status;
            Code = code;
        }
    }

    // ============================================================ HTTP

    /// <summary>Calls to the Tiller Reborn API (account + sync).</summary>
    public static class SyncClient
    {
        public const string DefaultServer = "https://tiller.novamisoft.ch/api";
        public const string SiteUrl = "https://tiller.novamisoft.ch";

        static readonly HttpClient Http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
        static readonly JsonSerializerOptions Json = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
            PropertyNameCaseInsensitive = true,
        };

        /// <summary>Server address to use: the one in Settings > Advanced, or the official one.</summary>
        public static string Server(SyncState s) => Normalize(s.ServerUrl);

        public static string Normalize(string url) =>
            string.IsNullOrWhiteSpace(url) ? DefaultServer : url.Trim().TrimEnd('/');

        /// <summary>https, or http only to this PC (local test server): never send a password or a token in clear.</summary>
        public static bool IsSecure(string server) =>
            Uri.TryCreate(server, UriKind.Absolute, out var u) &&
            (u.Scheme == Uri.UriSchemeHttps || (u.Scheme == Uri.UriSchemeHttp && u.IsLoopback));

        static async Task<T> SendAsync<T>(HttpMethod method, string server, string path, string token, object body)
        {
            if (!IsSecure(server)) throw new ApiException(0, "insecure_server");
            using (var req = new HttpRequestMessage(method, server + path))
            {
                if (token != null) req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                if (body != null)
                    req.Content = new StringContent(JsonSerializer.Serialize(body, body.GetType(), Json), Encoding.UTF8, "application/json");
                using (var res = await Http.SendAsync(req))
                {
                    var text = await res.Content.ReadAsStringAsync();
                    if (!res.IsSuccessStatusCode)
                    {
                        string code = null;
                        try { code = JsonSerializer.Deserialize<ErrorResponse>(text, Json)?.Error; } catch { }
                        var ra = res.Headers.RetryAfter;
                        TimeSpan? wait = ra?.Delta ?? (ra?.Date is DateTimeOffset d ? d - DateTimeOffset.UtcNow : (TimeSpan?)null);
                        throw new ApiException((int)res.StatusCode, code ?? ((int)res.StatusCode).ToString(CultureInfo.InvariantCulture))
                        {
                            RetryAfter = wait > TimeSpan.Zero ? wait : null,
                        };
                    }
                    if (typeof(T) == typeof(object)) return default;
                    return JsonSerializer.Deserialize<T>(text, Json);
                }
            }
        }

        public static async Task<(string Token, AccountInfo User)> LoginAsync(string server, string email, string password)
        {
            var r = await SendAsync<LoginResponse>(HttpMethod.Post, server, "/auth/login", null,
                new Dictionary<string, string>
                {
                    ["email"] = email,
                    ["password"] = password,
                    ["kind"] = "app",
                    ["name"] = Environment.MachineName,
                });
            return (r.Token, r.User);
        }

        /// <summary>Browser sign-in: exchanges the one-time code for an app session (see BrowserSignIn).</summary>
        public static async Task<(string Token, AccountInfo User)> AppTokenAsync(string server, string code, string verifier)
        {
            var r = await SendAsync<LoginResponse>(HttpMethod.Post, server, "/auth/app-token", null,
                new Dictionary<string, string> { ["code"] = code, ["verifier"] = verifier });
            return (r.Token, r.User);
        }

        public static Task LogoutAsync(string server, string token) =>
            SendAsync<object>(HttpMethod.Post, server, "/auth/logout", token, new Dictionary<string, string>());

        public static Task<AccountInfo> MeAsync(string server, string token) =>
            SendAsync<AccountInfo>(HttpMethod.Get, server, "/me", token, null);

        public static Task<SyncResponse> SyncAsync(string server, string token, SyncRequest request) =>
            SendAsync<SyncResponse>(HttpMethod.Post, server, "/sync", token, request);

        // ------------------------------------------------------------ dates on the wire: UTC, ISO 8601

        public static string ToWire(DateTime? t) =>
            t == null ? null : t.Value.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.ffffff'Z'", CultureInfo.InvariantCulture);

        /// <summary>Wire date -> UTC DateTime (Kind = Utc), or null.</summary>
        public static DateTime? FromWire(string s)
        {
            if (string.IsNullOrEmpty(s)) return null;
            if (DateTime.TryParse(s, CultureInfo.InvariantCulture,
                    DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var t))
                return t;
            return null;
        }
    }

    // ============================================================ data side of the sync

    public partial class Store
    {
        /// <summary>Records per request (the server accepts up to 5000).</summary>
        const int PushBatch = 2000;

        DateTime PushedUntil => Data.Sync.PushedUntil ?? DateTime.MinValue;

        bool SettingsPending => Data.Settings.MinEntryUpdated != null && Data.Settings.MinEntryUpdated > PushedUntil;

        public bool HasPendingChanges =>
            (Data.Sync.PersonalAccess && (
                SettingsPending
                || Data.Tombstones.Any(t => t.TeamId == null)
                || Data.Projects.Any(p => (p.Updated ?? DateTime.MaxValue) > PushedUntil)
                || Data.Entries.Any(e => (e.Updated ?? DateTime.MaxValue) > PushedUntil)))
            || HasPendingTeamChanges;

        static SyncProject ToWire(Project p) => new SyncProject
        {
            Id = p.Id,
            Name = p.Name,
            Color = p.Color,
            IsFolder = p.IsFolder,
            ParentId = p.IsFolder ? null : p.ParentId,
            Position = p.Position,
            // folders too; Money.None (projects) = no amount even in a folder with a rate
            RateKind = Money.IsKind(p.RateKind) && p.Rate != null ? p.RateKind : (!p.IsFolder && p.RateKind == Money.None ? Money.None : null),
            Rate = Money.IsKind(p.RateKind) ? p.Rate : null,
            Currency = Money.IsKind(p.RateKind) ? p.Currency : null,
            Created = p.Created.Year < 2000 ? null : SyncClient.ToWire(p.Created), // very old data may have none
            Updated = SyncClient.ToWire(p.Updated),
        };

        static SyncEntry ToWire(TimeEntry e) => new SyncEntry
        {
            Id = e.Id,
            ProjectId = e.ProjectId,
            Start = SyncClient.ToWire(e.Start),
            End = SyncClient.ToWire(e.End),
            Note = e.Note ?? "", // "" = no comment (null would mean an old client: the server keeps its own)
            RateKind = Money.IsKind(e.RateKind) ? e.RateKind : null,
            Rate = Money.IsKind(e.RateKind) ? e.Rate : null,
            Currency = Money.IsKind(e.RateKind) ? e.Currency : null,
            Updated = SyncClient.ToWire(e.Updated),
        };

        /// <summary>Everything changed or deleted here since the last successful sync, in batches.
        /// Always at least one request (possibly empty: it still fetches the server's changes).</summary>
        public List<SyncRequest> PendingChanges()
        {
            // no personal access (see SyncState.PersonalAccess): the personal changes wait, the teams sync
            var since = Data.Sync.PersonalAccess ? PushedUntil : DateTime.MaxValue;
            bool personal = Data.Sync.PersonalAccess;
            var projects = Data.Projects.Where(p => (p.Updated ?? DateTime.MaxValue) > since).Select(ToWire)
                .Concat(Data.Tombstones.Where(t => personal && t.IsProject && t.TeamId == null).Select(t => new SyncProject
                {
                    Id = t.Id, Name = "", Updated = SyncClient.ToWire(t.Updated), Deleted = true,
                }));
            var entries = Data.Entries.Where(e => (e.Updated ?? DateTime.MaxValue) > since).Select(ToWire)
                .Concat(Data.Tombstones.Where(t => personal && !t.IsProject && t.Start != null && t.TeamId == null).Select(t => new SyncEntry
                {
                    Id = t.Id, ProjectId = t.ProjectId, Start = SyncClient.ToWire(t.Start),
                    End = SyncClient.ToWire(t.End), Updated = SyncClient.ToWire(t.Updated), Deleted = true,
                }))
                .Concat(PendingTeamEntries());

            // projects first: entries refer to them
            var batches = new List<SyncRequest> { new SyncRequest() };
            if (personal && SettingsPending)
                batches[0].Settings = new SyncSettings
                {
                    MinEntrySeconds = Data.Settings.MinEntrySeconds,
                    Currency = Data.Settings.Currency,
                    HideAmounts = Data.Settings.HideAmounts,
                    IdleMinutes = Data.Settings.IdleMinutes,
                    Updated = SyncClient.ToWire(Data.Settings.MinEntryUpdated),
                };
            int count = 0;
            SyncRequest Current()
            {
                if (count == PushBatch) { batches.Add(new SyncRequest()); count = 0; }
                count++;
                return batches[batches.Count - 1];
            }
            foreach (var p in projects) Current().Projects.Add(p);
            foreach (var e in entries) Current().Entries.Add(e);
            return batches;
        }

        /// <summary>Applies what the server sent: each record replaces ours only if it is more recent.
        /// Does not save: CompleteSync does, once everything is received.</summary>
        public bool ApplyRemote(SyncResponse r, SyncSettings sent = null)
        {
            ApplyRemoteSettings(r.Settings, sent);
            bool changed = false;
            var projectTombs = new Dictionary<string, Tombstone>();
            var entryTombs = new Dictionary<string, Tombstone>();
            foreach (var t in Data.Tombstones)
                if (t.TeamId == null) (t.IsProject ? projectTombs : entryTombs)[t.Id] = t;

            foreach (var rp in r.Projects ?? new List<SyncProject>())
            {
                if (string.IsNullOrEmpty(rp.Id)) continue;
                var updated = SyncClient.FromWire(rp.Updated) ?? DateTime.MinValue;
                var local = Find(rp.Id);
                projectTombs.TryGetValue(rp.Id, out var tomb);
                var mine = local?.Updated ?? tomb?.Updated;
                if (mine != null && mine >= updated) continue; // ours is the same or newer

                if (tomb != null) Data.Tombstones.Remove(tomb);
                if (rp.Deleted)
                {
                    if (local != null)
                    {
                        foreach (var c in ChildrenOf(local.Id)) c.ParentId = null; // their own records follow
                        Data.Projects.Remove(local);
                        Data.Entries.RemoveAll(e => e.ProjectId == local.Id);
                        if (Data.LastProjectId == local.Id) Data.LastProjectId = null;
                        changed = true;
                    }
                    continue;
                }
                if (local == null)
                {
                    local = new Project { Id = rp.Id };
                    Data.Projects.Add(local);
                }
                local.Name = rp.Name ?? "";
                local.Color = string.IsNullOrEmpty(rp.Color) ? Palette.Colors[0] : rp.Color;
                local.IsFolder = rp.IsFolder;
                local.ParentId = rp.IsFolder ? null : rp.ParentId;
                local.Position = rp.Position;
                bool rated = Money.IsKind(rp.RateKind) && rp.Rate != null;
                local.RateKind = rated ? rp.RateKind : (!rp.IsFolder && rp.RateKind == Money.None ? Money.None : null);
                local.Rate = rated ? rp.Rate : null;
                local.Currency = rated && Money.IsCurrency(rp.Currency) ? rp.Currency : null;
                local.Created = SyncClient.FromWire(rp.Created)?.ToLocalTime() ?? local.Created;
                local.Updated = updated;
                changed = true;
            }

            var entries = new Dictionary<string, TimeEntry>();
            foreach (var e in Data.Entries) entries[e.Id] = e;
            foreach (var re in r.Entries ?? new List<SyncEntry>())
            {
                if (string.IsNullOrEmpty(re.Id)) continue;
                var updated = SyncClient.FromWire(re.Updated) ?? DateTime.MinValue;
                entries.TryGetValue(re.Id, out var local);
                entryTombs.TryGetValue(re.Id, out var tomb);
                var mine = local?.Updated ?? tomb?.Updated;
                if (mine != null && mine >= updated) continue;

                if (tomb != null) Data.Tombstones.Remove(tomb);
                if (re.Deleted)
                {
                    if (local != null)
                    {
                        Data.Entries.Remove(local);
                        entries.Remove(re.Id);
                        changed = true;
                    }
                    continue;
                }
                var start = SyncClient.FromWire(re.Start);
                if (start == null) continue;
                if (local == null)
                {
                    local = new TimeEntry { Id = re.Id };
                    Data.Entries.Add(local);
                    entries[re.Id] = local;
                }
                local.ProjectId = re.ProjectId;
                local.Start = start.Value.ToLocalTime();
                local.End = SyncClient.FromWire(re.End)?.ToLocalTime();
                local.Note = TimeEntry.CleanNote(re.Note);
                bool frozen = Money.IsKind(re.RateKind) && re.Rate != null && Money.IsCurrency(re.Currency);
                local.RateKind = frozen ? re.RateKind : null;
                local.Rate = frozen ? re.Rate : null;
                local.Currency = frozen ? re.Currency : null;
                local.Updated = updated;
                changed = true;
            }
            changed |= ApplyTeams(r.Teams);
            return changed;
        }

        /// <summary>Takes the account's settings if they are more recent than ours (null = never set
        /// on the account: ours stay and are sent once we change them). The answer to the request that
        /// carried our change is taken as is, unless we changed it again meanwhile: the server caps dates
        /// at its own clock, so a PC whose clock runs ahead would otherwise ignore the website's changes.</summary>
        void ApplyRemoteSettings(SyncSettings rs, SyncSettings sent)
        {
            var updated = SyncClient.FromWire(rs?.Updated);
            if (updated == null) return;
            var st = Data.Settings;
            bool answerToOurs = sent != null && SyncClient.ToWire(st.MinEntryUpdated) == sent.Updated;
            if (!answerToOurs && st.MinEntryUpdated != null && st.MinEntryUpdated >= updated) return;
            st.MinEntrySeconds = Math.Clamp(rs.MinEntrySeconds, 0, AppSettings.MaxMinEntrySeconds);
            if (Money.IsCurrency(rs.Currency)) st.Currency = rs.Currency; // null: server older than the rates
            if (rs.HideAmounts != null) st.HideAmounts = rs.HideAmounts.Value;
            if (rs.IdleMinutes != null) st.IdleMinutes = Math.Clamp(rs.IdleMinutes.Value, 0, AppSettings.MaxIdleMinutes);
            st.MinEntryUpdated = updated;
        }

        /// <summary>After a successful sync: remember what was sent and received, tidy up, save.</summary>
        /// <param name="personalSent">The personal changes were sent and the server took them (personal access).</param>
        public void CompleteSync(DateTime started, long cursor, bool personalSent = true)
        {
            if (personalSent)
            {
                Data.Sync.PushedUntil = started;
                Data.Tombstones.RemoveAll(t => t.TeamId == null && t.Updated < started); // sent
            }
            Data.Sync.TeamsPushedUntil = started;
            Data.Tombstones.RemoveAll(t => t.TeamId != null && t.Updated < started);
            Data.Sync.Cursor = cursor;
            Data.Sync.LastSync = DateTime.UtcNow;
            Tidy();
            Save();
        }

        /// <summary>Keeps the data coherent after changes from elsewhere. Fixes made here count as
        /// local changes, so the next sync sends them.</summary>
        void Tidy()
        {
            var stamp = Stamp();
            // a project's folder must exist (it may have been deleted on another computer)
            var folderIds = new HashSet<string>(Data.Projects.Where(p => p.IsFolder).Select(p => p.Id));
            foreach (var p in Data.Projects)
                if (p.ParentId != null && (p.IsFolder || !folderIds.Contains(p.ParentId)))
                {
                    p.ParentId = null;
                    p.Updated = stamp;
                }
            // one running timer at most: started on two computers -> the older one stops when the newer started
            var running = AllMine.Where(e => e.End == null).OrderByDescending(e => e.Start).ToList();
            for (int i = 1; i < running.Count; i++)
            {
                var e = running[i];
                e.End = running[0].Start > e.Start ? running[0].Start : e.Start;
                e.Updated = stamp;
            }
            if (Data.LastProjectId != null && FindIn(Data.LastTeamId, Data.LastProjectId) == null)
            {
                Data.LastProjectId = null;
                Data.LastTeamId = null;
            }
        }

        public void SignIn(string serverUrl, string email, string token)
        {
            var st = Data.Sync;
            st.ServerUrl = SyncClient.Normalize(serverUrl) == SyncClient.DefaultServer ? null : SyncClient.Normalize(serverUrl);
            st.Email = email;
            st.Token = token;
            st.Cursor = 0;          // receive everything the account has
            st.PushedUntil = null;  // and send everything this PC has
            st.LastSync = null;
            ForgetTeams();          // the teams come from the account
            Save();
        }

        /// <summary>Signs out: the data stays on this PC.</summary>
        public void SignOut()
        {
            var st = Data.Sync;
            st.Token = null;
            st.Cursor = 0;
            st.PushedUntil = null;
            st.LastSync = null;
            ForgetTeams();          // no teams without an account
            Save();
        }
    }
}
