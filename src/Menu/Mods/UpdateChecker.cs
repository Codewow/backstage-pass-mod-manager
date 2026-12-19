using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using BackstagePass.ModManager.Core;

namespace BackstagePass.ModManager.Mods;

internal enum UpdateState { Checking, UpToDate, Available, NoInfo, Downloading, Downloaded, Failed }

internal sealed class UpdateInfo
{
    public UpdateState State;
    public string Message = "";
    public string Latest;
    public string AssetName, AssetUrl;
}

/// <summary>
/// GitHub release update checks: GET /repos/&lt;owner&gt;/&lt;repo&gt;/releases/latest, unauthenticated, at most once per mod per
/// session, honouring the rate-limit headers. Private or missing repositories (404) quietly show "no update info".
/// </summary>
internal static class UpdateChecker
{
    static readonly ConcurrentDictionary<string, UpdateInfo> Results = new(StringComparer.OrdinalIgnoreCase);
    static DateTime _blockedUntil = DateTime.MinValue;
    static readonly Lazy<HttpClient> Http = new(() =>
    {
        var h = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        h.DefaultRequestHeaders.UserAgent.ParseAdd($"BackstagePassModManager/{ManagerInfo.Version}");
        h.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        h.DefaultRequestHeaders.Add("X-GitHub-Api-Version", "2022-11-28");
        return h;
    });

    public static UpdateInfo Get(string id) => id != null && Results.TryGetValue(id, out var r) ? r : null;

    /// <summary>Starts checks for every mod with updates.github that has not been checked this session.</summary>
    public static int CheckAll(ModsSnapshot snap)
    {
        int n = 0;
        foreach (var row in snap.Rows.Where(r => r.Github != null && r.Candidate?.Valid == true && r.Decision.Status != ModStatus.Duplicate))
        {
            var id = row.Id; var repo = row.Github; var cur = row.Candidate.Manifest.Version;
            var info = new UpdateInfo { State = UpdateState.Checking, Message = "checking..." };
            if (!Results.TryAdd(id, info)) continue;   // once per mod per session
            n++;
            Task.Run(() => Check(id, repo, cur, info));
        }
        return n;
    }

    static async Task Check(string id, string repo, SemVer current, UpdateInfo info)
    {
        try
        {
            if (DateTime.UtcNow < _blockedUntil) { Set(info, UpdateState.NoInfo, $"GitHub rate limit reached; try again after {_blockedUntil.ToLocalTime():HH:mm}"); return; }
            using var resp = await Http.Value.GetAsync($"https://api.github.com/repos/{repo}/releases/latest").ConfigureAwait(false);
            ReadRateLimit(resp);
            if (resp.StatusCode == HttpStatusCode.NotFound || resp.StatusCode == HttpStatusCode.Unauthorized)
            { Set(info, UpdateState.NoInfo, "no update info"); return; }   // private repo or no releases yet
            if (resp.StatusCode == HttpStatusCode.Forbidden || (int)resp.StatusCode == 429)
            { Set(info, UpdateState.NoInfo, "no update info (GitHub rate limit)"); return; }
            if (!resp.IsSuccessStatusCode) { Set(info, UpdateState.NoInfo, $"no update info (HTTP {(int)resp.StatusCode})"); return; }

            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync().ConfigureAwait(false));
            var root = doc.RootElement;
            var tag = root.TryGetProperty("tag_name", out var t) ? t.GetString() : null;
            if (!SemVer.TryParse(tag, out var latest, loose: true)) { Set(info, UpdateState.NoInfo, $"no update info (release tag '{tag}' is not a version)"); return; }
            info.Latest = latest.ToString();
            if (latest <= current) { Set(info, UpdateState.UpToDate, $"up to date ({current})"); return; }
            // the mod zip: a .zip asset, preferring one named after the mod id
            if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
            {
                var zips = assets.EnumerateArray()
                    .Select(a => (Name: a.TryGetProperty("name", out var n) ? n.GetString() : null, Url: a.TryGetProperty("browser_download_url", out var u) ? u.GetString() : null))
                    .Where(a => a.Name != null && a.Url != null && a.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                    .OrderByDescending(a => a.Name.StartsWith(id, StringComparison.OrdinalIgnoreCase)).ToList();
                if (zips.Count > 0) { info.AssetName = zips[0].Name; info.AssetUrl = zips[0].Url; }
            }
            Set(info, UpdateState.Available, info.AssetUrl != null ? $"update available: {latest}" : $"{latest} released (no mod zip attached; see the website)");
        }
        catch (Exception e) { Set(info, UpdateState.NoInfo, "no update info (" + e.GetType().Name + ")"); Plugin.L.LogInfo($"Update check {repo}: {e.Message}"); }
    }

    static void ReadRateLimit(HttpResponseMessage resp)
    {
        try
        {
            if (resp.Headers.TryGetValues("X-RateLimit-Remaining", out var rem) && rem.FirstOrDefault() == "0" &&
                resp.Headers.TryGetValues("X-RateLimit-Reset", out var reset) && long.TryParse(reset.FirstOrDefault(), out var epoch))
                _blockedUntil = DateTimeOffset.FromUnixTimeSeconds(epoch).UtcDateTime;
            if (resp.Headers.RetryAfter?.Delta is TimeSpan ra) _blockedUntil = DateTime.UtcNow + ra;
        }
        catch { }
    }

    static void Set(UpdateInfo i, UpdateState s, string msg) { i.Message = msg; i.State = s; }

    /// <summary>
    /// Downloads the release zip into Mods\ after checking it is a valid mod with the same id and a newer version.
    /// The old zip is renamed to .bak (deleted after the next successful start) and the update applies on restart.
    /// </summary>
    public static void Download(ModRow row, Action<string> done)
    {
        var info = Get(row.Id);
        if (info?.AssetUrl == null) { done?.Invoke("No download available."); return; }
        info.State = UpdateState.Downloading; info.Message = "downloading...";
        var layout = Plugin.Layout;
        var id = row.Id; var oldSource = row.Candidate.SourcePath; var current = row.Candidate.Manifest.Version;
        Task.Run(async () =>
        {
            string msg;
            var tmpDir = Path.Combine(layout.ModsDir, ".download");
            var tmp = Path.Combine(tmpDir, Guid.NewGuid().ToString("N") + ".zip.part");
            try
            {
                Directory.CreateDirectory(tmpDir);
                using (var resp = await Http.Value.GetAsync(info.AssetUrl, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false))
                {
                    resp.EnsureSuccessStatusCode();
                    using var s = await resp.Content.ReadAsStreamAsync().ConfigureAwait(false);
                    using var f = File.Create(tmp);
                    await s.CopyToAsync(f).ConfigureAwait(false);
                }
                var c = ModScanner.Inspect(tmp);
                if (!c.Valid) throw new InvalidDataException("the downloaded file is not a valid mod zip: " + string.Join("; ", c.Errors));
                if (!string.Equals(c.Id, id, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException($"the download is a different mod ({c.Id})");
                if (c.Manifest.Version <= current) throw new InvalidDataException($"the download is not newer ({c.Manifest.Version})");

                // old copy -> .bak (zip) or Mods\.removed (folder / dll); remembered so the next start can clean up
                string bak = null;
                if (File.Exists(oldSource) && oldSource.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                {
                    bak = FileUtil.FreePath(layout.ModsDir, Path.GetFileName(oldSource) + ".bak");
                    File.Move(oldSource, bak);
                }
                else if (File.Exists(oldSource) || Directory.Exists(oldSource)) ModsModel.MoveToRemoved(oldSource);
                var name = info.AssetName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) ? Path.GetFileName(info.AssetName) : $"{id}-{c.Manifest.Version}.zip";
                var dst = FileUtil.FreePath(layout.ModsDir, name);
                File.Move(tmp, dst);
                if (bak != null)
                {
                    var state = Json.Load<ManagerState>(layout.StatePath, out _);
                    state.PendingBackups.Add(new PendingBackup { Id = id, Path = bak, NewVersion = c.Manifest.Version.ToString() });
                    Json.Save(layout.StatePath, state);
                }
                Set(info, UpdateState.Downloaded, $"{c.Manifest.Version} downloaded - restart to apply");
                msg = $"{row.Name} {c.Manifest.Version} downloaded. Restart the game to apply it.";
                Plugin.L.LogInfo($"Update {id} {c.Manifest.Version} saved as {Path.GetFileName(dst)}");
            }
            catch (Exception e)
            {
                Set(info, UpdateState.Failed, "download failed: " + e.Message);
                msg = $"{row.Name}: download failed ({e.Message})";
                Plugin.L.LogWarning($"Update download {id}: {e}");
            }
            finally
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
                try { if (Directory.Exists(tmpDir) && !Directory.EnumerateFileSystemEntries(tmpDir).Any()) Directory.Delete(tmpDir); } catch { }
            }
            MainThread.Post(() => { ModsModel.Refresh(); done?.Invoke(msg); });
        });
    }
}
