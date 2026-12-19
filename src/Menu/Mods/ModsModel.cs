using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using BackstagePass.ModManager.Core;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Unity.IL2CPP;

namespace BackstagePass.ModManager.Mods;

/// <summary>One line of the mod list.</summary>
internal sealed class ModRow
{
    public string Id = "", Name = "", Version = "", Author = "", Description = "", Website, Github, Source = "";
    public ModCandidate Candidate;
    public ModDecision Decision;
    public bool Enabled = true;
    public bool HasPlugins, HasSongs, HasConfig;
    public bool ContentOnly => !HasPlugins && (HasSongs || HasConfig);
    /// <summary>Plugin files differ from what is installed: applies on restart.</summary>
    public PluginChange PendingPlugin;
    /// <summary>Songs differ from what is installed: can apply live.</summary>
    public bool PendingContent;
    /// <summary>BepInEx plugins of this mod that are loaded now.</summary>
    public List<PluginInfo> Loaded = new();
    /// <summary>Status at game start (from the patcher's report).</summary>
    public string StartupStatus;
    /// <summary>A loaded plugin that was not installed through Mods\ (manual install, or the manager itself).</summary>
    public bool Unmanaged;
    public bool IsManager;
}

internal sealed class ModsSnapshot
{
    public List<ModRow> Rows = new();
    public List<ModDecision> Decisions = new();
    public List<string> Messages = new();
    public bool RestartNeeded => Rows.Any(r => r.PendingPlugin != PluginChange.None);
    public DateTime At = DateTime.UtcNow;
}

/// <summary>Mod list, state changes and file operations for the in-game menu. Disk work runs off the main thread.</summary>
internal static class ModsModel
{
    static volatile ModsSnapshot _current;
    static volatile bool _refreshing;
    static bool _refreshAgain;
    static readonly object Gate = new();

    public static ModsSnapshot Current => _current;
    public static bool Refreshing => _refreshing;
    public static StatusReport Startup { get; private set; }
    /// <summary>Set when a songs change was made in-game but the song loader cannot rescan live.</summary>
    public static bool SongsNeedRestart { get; set; }
    public static ModLayout Layout => Plugin.Layout;

    public static void Init()
    {
        Startup = Json.Load<StatusReport>(Layout.StatusPath, out var err);
        if (err != null) Plugin.L.LogWarning(err);
        Refresh();
    }

    public static void Refresh()
    {
        lock (Gate)
        {
            if (_refreshing) { _refreshAgain = true; return; }
            _refreshing = true;
        }
        Task.Run(() =>
        {
            while (true)
            {
                try { _current = Build(); }
                catch (Exception e) { Plugin.L.LogError("Reading Mods failed: " + e); }
                lock (Gate)
                {
                    if (!_refreshAgain) { _refreshing = false; break; }
                    _refreshAgain = false;
                }
            }
        });
    }

    static ModsSnapshot Build()
    {
        var snap = new ModsSnapshot();
        var state = Json.Load<ManagerState>(Layout.StatePath, out var se);
        if (se != null) snap.Messages.Add(se);
        var rec = Json.Load<InstalledRecord>(Layout.InstalledPath, out _);
        rec.Mods = new Dictionary<string, InstalledMod>(rec.Mods ?? new(), StringComparer.OrdinalIgnoreCase);
        var candidates = ModScanner.Scan(Layout.ModsDir);
        var decisions = Resolver.Resolve(candidates, state.Disabled, ManagerInfo.SemVersion);
        snap.Decisions = decisions;
        var plan = SyncEngine.PlanPlugins(Layout, decisions, rec);
        var loaded = LoadedPlugins();

        foreach (var d in decisions)
        {
            var c = d.Candidate; var m = c.Manifest;
            var row = new ModRow
            {
                Id = c.DisplayId, Name = c.DisplayName, Version = m?.Version?.ToString() ?? "?", Author = m?.Author ?? "",
                Description = m?.Description ?? "", Website = m?.Website ?? "", Github = m?.UpdatesGithub, Source = c.SourceName,
                Candidate = c, Decision = d,
                Enabled = !state.IsDisabled(c.DisplayId),
                HasPlugins = c.PluginFiles.Count > 0,
                HasSongs = m?.Content.ContainsKey("songs") == true,
                HasConfig = m?.Content.ContainsKey("config") == true,
            };
            if (d.Status != ModStatus.Duplicate && c.Id != null && plan.TryGetValue(c.Id, out var ch)) row.PendingPlugin = ch;
            if (d.Status == ModStatus.Install && row.HasSongs)
                row.PendingContent = !rec.Mods.TryGetValue(c.Id, out var im) || im.ContentFingerprint != c.Fingerprint;
            else if (c.Id != null && rec.Mods.TryGetValue(c.Id, out var im2) && im2.ContentFiles.Count > 0 && d.Status != ModStatus.Duplicate)
                row.PendingContent = true;
            if (c.Id != null)
            {
                var dir = Layout.ModPluginDir(c.Id) + Path.DirectorySeparatorChar;
                row.Loaded = loaded.Where(p => p.Location != null && p.Location.StartsWith(dir, StringComparison.OrdinalIgnoreCase)).ToList();
            }
            row.StartupStatus = Startup?.Mods.FirstOrDefault(s => string.Equals(s.Id, row.Id, StringComparison.OrdinalIgnoreCase) && s.Source == row.Source)?.Status;
            snap.Rows.Add(row);
        }

        // installed mods whose source is gone from Mods\ (uninstalled at the next start)
        foreach (var (id, ch) in plan.Where(p => p.Value == PluginChange.Remove))
            if (!snap.Rows.Any(r => string.Equals(r.Id, id, StringComparison.OrdinalIgnoreCase) && r.Decision.Status != ModStatus.Duplicate))
                snap.Rows.Add(new ModRow { Id = id, Name = id, Version = rec.Mods.TryGetValue(id, out var im) ? im.Version : "?", Source = "(removed)", PendingPlugin = ch, Enabled = false,
                                           Loaded = loaded.Where(p => p.Location != null && p.Location.StartsWith(Layout.ModPluginDir(id) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)).ToList() });

        // loaded plugins that did not come from Mods\ (manual installs, the manager itself): settings only
        foreach (var p in loaded)
        {
            if (snap.Rows.Any(r => r.Loaded.Contains(p))) continue;
            bool me = p.Metadata?.GUID == ManagerInfo.PluginGuid;
            snap.Rows.Add(new ModRow
            {
                Id = p.Metadata?.GUID ?? "?", Name = p.Metadata?.Name ?? "?", Version = p.Metadata?.Version?.ToString() ?? "?",
                Source = me ? "mod manager" : "installed manually (BepInEx\\plugins)", Unmanaged = true, IsManager = me,
                Loaded = new List<PluginInfo> { p },
                Description = me ? "This mod manager." : "A BepInEx plugin that was not installed through the Mods folder.",
            });
        }
        snap.Rows = snap.Rows.OrderBy(r => r.IsManager ? 0 : r.Unmanaged ? 2 : 1).ThenBy(r => r.Name, StringComparer.OrdinalIgnoreCase).ToList();
        return snap;
    }

    public static List<PluginInfo> LoadedPlugins()
    {
        try { return IL2CPPChainloader.Instance?.Plugins?.Values.ToList() ?? new(); }
        catch { return new(); }
    }

    public static ConfigFile ConfigOf(PluginInfo p)
    {
        try { return (p.Instance as BasePlugin)?.Config; } catch { return null; }
    }

    // ------------------------------------------------------------------ actions

    public static void SetEnabled(IEnumerable<string> ids, bool enabled)
    {
        var state = Json.Load<ManagerState>(Layout.StatePath, out var err);
        if (err != null) throw new IOException(err + " - fix or delete it first");
        foreach (var id in ids) state.SetEnabled(id, enabled);
        Json.Save(Layout.StatePath, state);
        Plugin.L.LogInfo($"{(enabled ? "Enabled" : "Disabled")}: {string.Join(", ", ids)}");
    }

    /// <summary>Copies a validated mod into Mods\. Older copies of the same id are moved to Mods\.removed\.</summary>
    public static string Install(string path, out ModCandidate cand)
    {
        cand = ModScanner.Inspect(path);
        if (!cand.Valid) throw new InvalidDataException(string.Join("; ", cand.Errors.DefaultIfEmpty("not a valid mod")));
        Directory.CreateDirectory(Layout.ModsDir);
        var full = Path.GetFullPath(path);
        if (FileUtil.IsUnder(full, Layout.ModsDir) && !FileUtil.IsUnder(full, Layout.RemovedDir)) return full;   // already there
        var id = cand.Id;
        foreach (var old in ModScanner.Scan(Layout.ModsDir).Where(c => c.Valid && string.Equals(c.Id, id, StringComparison.OrdinalIgnoreCase)))
            MoveToRemoved(old.SourcePath);
        var name = Path.GetFileName(full.TrimEnd('\\', '/'));
        var dst = FileUtil.FreePath(Layout.ModsDir, name);
        if (Directory.Exists(full)) CopyDir(full, dst); else File.Copy(full, dst);
        Plugin.L.LogInfo($"Added {cand.Manifest.Name} {cand.Manifest.Version} to Mods ({Path.GetFileName(dst)})");
        return dst;
    }

    public static string MoveToRemoved(string source)
    {
        Directory.CreateDirectory(Layout.RemovedDir);
        var dst = FileUtil.FreePath(Layout.RemovedDir, Path.GetFileName(source.TrimEnd('\\', '/')));
        if (Directory.Exists(source)) Directory.Move(source, dst); else File.Move(source, dst);
        Plugin.L.LogInfo($"Moved {Path.GetFileName(source)} to Mods\\.removed");
        return dst;
    }

    static void CopyDir(string src, string dst)
    {
        foreach (var f in Directory.EnumerateFiles(src, "*", SearchOption.AllDirectories))
        {
            var t = Path.Combine(dst, Path.GetRelativePath(src, f));
            Directory.CreateDirectory(Path.GetDirectoryName(t));
            File.Copy(f, t);
        }
    }

    /// <summary>
    /// Applies content (songs, config defaults) now, without touching plugins, then asks the song loader to rescan.
    /// Runs the disk work in the background; <paramref name="done"/> is called on the main thread with a message.
    /// </summary>
    public static void ApplyContentLive(Action<string> done)
    {
        Task.Run(() =>
        {
            SyncResult r = null; string err = null;
            try { r = SyncEngine.Run(Layout, new SyncOptions { Plugins = false, Content = true, Phase = "in-game" }, new LogAdapter()); }
            catch (Exception e) { err = e.Message; }
            MainThread.Post(() =>
            {
                string msg;
                if (err != null) msg = "Could not apply: " + err;
                else if (r != null && r.ContentChanged)
                {
                    PushSongFoldersToLoader();
                    if (RequestSongRescan()) msg = "Songs updated - the song list is refreshing.";
                    else { SongsNeedRestart = true; msg = "Songs installed - restart the game to see them (the song loader can't refresh live)."; }
                }
                else msg = "Done.";
                Refresh();
                done?.Invoke(msg);
            });
        });
    }

    /// <summary>The loader keeps its settings in memory; give it the new ExtraSongFolders value the sync wrote to its .cfg.</summary>
    static void PushSongFoldersToLoader()
    {
        try
        {
            var p = LoadedPlugins().FirstOrDefault(x => x.Metadata?.GUID == ManagerInfo.SongLoaderGuid);
            var cfg = p == null ? null : ConfigOf(p);
            if (cfg == null) return;
            var def = new ConfigDefinition(ManagerInfo.SongFoldersSection, ManagerInfo.SongFoldersKey);
            if (!cfg.ContainsKey(def)) return;
            var fileValue = new SongFolderCfgFile(Layout.SongLoaderConfigPath).Get() ?? "";
            var entry = cfg[def];
            if (entry.GetSerializedValue() != fileValue) entry.SetSerializedValue(fileValue);
        }
        catch (Exception e) { Plugin.L.LogWarning("Could not update the song loader's live settings: " + e.Message); }
    }

    /// <summary>Calls the song loader's public static BackstagePass.Game.CustomSongs.RequestRescan() if it has one.</summary>
    public static bool RequestSongRescan()
    {
        try
        {
            var t = HarmonyLib.AccessTools.TypeByName("BackstagePass.Game.CustomSongs");
            var m = t?.GetMethod("RequestRescan", BindingFlags.Public | BindingFlags.Static, null, Type.EmptyTypes, null);
            if (m == null) return false;
            m.Invoke(null, null);
            Plugin.L.LogInfo("Asked the song loader to rescan");
            return true;
        }
        catch (Exception e) { Plugin.L.LogWarning("Song rescan failed: " + e.Message); return false; }
    }

    /// <summary>Mod zips in the user's Downloads folder (top level), read in the background.</summary>
    public static List<ModCandidate> ScanDownloads(out string folder)
    {
        folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        var list = new List<ModCandidate>();
        if (!Directory.Exists(folder)) return list;
        foreach (var z in Directory.EnumerateFiles(folder, "*.zip", SearchOption.TopDirectoryOnly).OrderByDescending(File.GetLastWriteTimeUtc).Take(100))
        {
            var c = ModScanner.Inspect(z);
            if (c.Manifest != null || !c.Errors.Any(e => e.StartsWith("not a mod zip", StringComparison.Ordinal))) list.Add(c);
        }
        return list;
    }

    sealed class LogAdapter : ILog
    {
        public void Info(string m) => Plugin.L.LogInfo(m);
        public void Warn(string m) => Plugin.L.LogWarning(m);
        public void Error(string m) => Plugin.L.LogError(m);
    }
}
