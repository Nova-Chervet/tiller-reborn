using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace TillerApp
{
    public enum UpdateState { Idle, Checking, UpToDate, Available, Downloading, Failed }

    /// <summary>A newer release found on GitHub.</summary>
    public class UpdateInfo
    {
        public Version Version { get; set; }
        public string PageUrl { get; set; }
        /// <summary>Download URL of the exe (TillerReborn.exe, or Tiller-x.y.z-win-x64.exe in older releases);
        /// null if the release has no exe.</summary>
        public string AssetUrl { get; set; }
        public long AssetSize { get; set; }
        /// <summary>SHA-256 of the exe as published by GitHub (hex), when available.</summary>
        public string Sha256 { get; set; }
    }

    /// <summary>
    /// Checks the latest GitHub release and replaces the running exe with the new one.
    /// Windows lets a running exe be renamed, so the update is: download Tiller.exe.new,
    /// rename Tiller.exe to Tiller.exe.old, rename the new file to Tiller.exe, start it, quit.
    /// The new instance waits for the old one to exit, then deletes Tiller.exe.old.
    /// </summary>
    public static class Updater
    {
        const string Repo = "Nova-Chervet/tiller-reborn";
        public const string ReleasesUrl = "https://github.com/" + Repo + "/releases";
        public const string AfterUpdateArg = "--after-update";

        /// <summary>Name of the exe on the PC, whatever version: kept across updates (shortcuts, startup).</summary>
        public const string ExeName = "Tiller Reborn.exe";
        /// <summary>Same file on the release page (GitHub turns spaces in file names into dots).</summary>
        const string AssetName = "TillerReborn.exe";

        /// <summary>Path of the running exe (Environment.ProcessPath does not follow a rename, see EnsureStableName).</summary>
        public static string ExePath { get; private set; } = Environment.ProcessPath;
        /// <summary>Path the exe was started from: the leftovers of an update (.old) are named after it.</summary>
        static readonly string StartPath = Environment.ProcessPath;

        /// <summary>
        /// A downloaded exe is named Tiller-x.y.z-win-x64.exe, and updates used to keep that name. Renames the running
        /// exe to "Tiller Reborn.exe" once (Windows allows renaming a running exe), unless that file already exists.
        /// Shortcuts to the old name stop working; the startup entry is rewritten by the caller.
        /// </summary>
        public static void EnsureStableName()
        {
            if (!CanSelfUpdate || ExePath == null) return;
            var target = Path.Combine(Path.GetDirectoryName(ExePath) ?? "", ExeName);
            if (string.Equals(Path.GetFullPath(ExePath), Path.GetFullPath(target), StringComparison.OrdinalIgnoreCase)) return;
            if (File.Exists(target)) return; // another copy is there: leave both alone
            try
            {
                File.Move(ExePath, target);
                ExePath = target;
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { } // read-only folder…
        }

        static readonly HttpClient Http = CreateClient();

        static HttpClient CreateClient()
        {
            var h = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
            h.DefaultRequestHeaders.UserAgent.ParseAdd("TillerReborn/" + Current.ToString(3)); // required by the GitHub API
            return h;
        }

        public static Version Current
        {
            get
            {
                var v = typeof(App).Assembly.GetName().Version ?? new Version(0, 0, 0);
                return new Version(v.Major, v.Minor, Math.Max(0, v.Build));
            }
        }

        /// <summary>CI builds that are not a tagged release are versioned 0.0.0: no automatic checks.</summary>
        public static bool IsDevBuild => Current == new Version(0, 0, 0);

        /// <summary>
        /// Only the single-file exe (the release format) can replace itself.
        /// A build from Visual Studio has Tiller.dll next to Tiller.exe.
        /// </summary>
        public static bool CanSelfUpdate =>
            ExePath != null && !File.Exists(Path.ChangeExtension(ExePath, ".dll"));

        /// <summary>Returns the latest release if it is newer than this version, otherwise null.</summary>
        public static async Task<UpdateInfo> CheckAsync(CancellationToken ct = default)
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, $"https://api.github.com/repos/{Repo}/releases/latest");
            req.Headers.Accept.ParseAdd("application/vnd.github+json");
            using var resp = await Http.SendAsync(req, ct);
            if (resp.StatusCode == HttpStatusCode.NotFound) return null; // no release published yet
            resp.EnsureSuccessStatusCode();

            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
            var root = doc.RootElement;
            string tag = root.GetProperty("tag_name").GetString() ?? "";
            if (!Version.TryParse(tag.TrimStart('v', 'V'), out var v)) return null; // e.g. "1.2.0-beta": ignored
            v = new Version(v.Major, v.Minor, Math.Max(0, v.Build));
            if (v <= Current) return null;

            var info = new UpdateInfo { Version = v, PageUrl = root.GetProperty("html_url").GetString() };
            // TillerReborn.exe; older releases only have Tiller-x.y.z-win-x64.exe
            var assets = root.GetProperty("assets").EnumerateArray().ToList();
            var asset = assets.FirstOrDefault(a => string.Equals(a.GetProperty("name").GetString(), AssetName, StringComparison.OrdinalIgnoreCase));
            if (asset.ValueKind == JsonValueKind.Undefined)
                asset = assets.FirstOrDefault(a => (a.GetProperty("name").GetString() ?? "").EndsWith("-win-x64.exe", StringComparison.OrdinalIgnoreCase));
            foreach (var a in asset.ValueKind == JsonValueKind.Undefined ? new List<JsonElement>() : new List<JsonElement> { asset })
            {
                info.AssetUrl = a.GetProperty("browser_download_url").GetString();
                info.AssetSize = a.GetProperty("size").GetInt64();
                if (a.TryGetProperty("digest", out var d) && d.ValueKind == JsonValueKind.String)
                {
                    string s = d.GetString() ?? "";
                    if (s.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase)) info.Sha256 = s.Substring(7);
                }
                break;
            }
            return info;
        }

        /// <summary>
        /// Downloads and verifies the new exe, swaps it with the running one and starts it.
        /// The caller must quit right after: the new instance waits for this one to exit.
        /// </summary>
        public static async Task InstallAsync(UpdateInfo info, bool startMinimized, IProgress<double> progress,
                                              CancellationToken ct = default)
        {
            if (info.AssetUrl == null) throw new InvalidOperationException("This release has no Windows exe.");
            // Without GitHub's checksum the file cannot be verified: better no update than an unknown exe.
            if (string.IsNullOrEmpty(info.Sha256))
                throw new InvalidOperationException("This release has no checksum: download it from the releases page.");
            string exe = ExePath;
            string newPath = exe + ".new", oldPath = exe + ".old";

            try
            {
                using var resp = await Http.GetAsync(info.AssetUrl, HttpCompletionOption.ResponseHeadersRead, ct);
                resp.EnsureSuccessStatusCode();
                long total = resp.Content.Headers.ContentLength ?? info.AssetSize;

                using var src = await resp.Content.ReadAsStreamAsync(ct);
                using var dst = new FileStream(newPath, FileMode.Create, FileAccess.Write, FileShare.None);
                using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                var buf = new byte[81920];
                long done = 0;
                int n, lastPercent = -1;
                while ((n = await src.ReadAsync(buf, ct)) > 0)
                {
                    await dst.WriteAsync(buf.AsMemory(0, n), ct);
                    sha.AppendData(buf, 0, n);
                    done += n;
                    int percent = total > 0 ? (int)Math.Min(100, done * 100 / total) : 0;
                    if (percent != lastPercent) { lastPercent = percent; progress?.Report(percent / 100.0); }
                }
                if (info.AssetSize > 0 && done != info.AssetSize)
                    throw new IOException("Incomplete download.");
                if (!Convert.ToHexString(sha.GetHashAndReset()).Equals(info.Sha256, StringComparison.OrdinalIgnoreCase))
                    throw new IOException("The downloaded file is corrupted (checksum mismatch).");
            }
            catch
            {
                TryDelete(newPath);
                throw;
            }

            TryDelete(oldPath);
            File.Move(exe, oldPath); // allowed while the exe is running
            try { File.Move(newPath, exe); }
            catch
            {
                File.Move(oldPath, exe); // put the current version back
                TryDelete(newPath);
                throw;
            }

            Process.Start(new ProcessStartInfo(exe)
            {
                Arguments = AfterUpdateArg + (startMinimized ? " --minimized" : ""),
                WorkingDirectory = Path.GetDirectoryName(exe),
                UseShellExecute = false,
            });
        }

        /// <summary>Removes the leftovers of a previous update.</summary>
        public static void CleanUp()
        {
            // after a rename (EnsureStableName), the previous version is still named after the old file
            foreach (var path in new[] { ExePath, StartPath })
            {
                if (path == null) continue;
                TryDelete(path + ".old");
                TryDelete(path + ".new");
            }
        }

        static void TryDelete(string path)
        {
            try { if (File.Exists(path)) File.Delete(path); } catch { }
        }
    }
}
