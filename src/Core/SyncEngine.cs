using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;

namespace BackstagePass.ModManager.Core;

/// <summary>Reads/writes the song loader's ExtraSongFolders value (semicolon-separated).</summary>
public interface ISongFolderSetting
{
    string Get();
    void Set(string value);
}

/// <summary>Edits the loader's .cfg file directly (used by the preloader, where no plugin is loaded yet).</summary>
public sealed class SongFolderCfgFile : ISongFolderSetting
{
    readonly string _path;
    public SongFolderCfgFile(string path) { _path = path; }
    public string Get() => CfgText.Load(_path).TryGet(ManagerInfo.SongFoldersSection, ManagerInfo.SongFoldersKey, out var v) ? v : "";
    public void Set(string value)
    {
        var cfg = CfgText.Load(_path);
        cfg.Set(ManagerInfo.SongFoldersSection, ManagerInfo.SongFoldersKey, value);
        cfg.Save(_path);
    }
}

public sealed class SyncOptions
{
    /// <summary>Install/update/remove plugin files. False while the game runs (loaded dlls cannot be replaced).</summary>
    public bool Plugins { get; set; } = true;
    /// <summary>Install/remove content (songs) and apply config defaults.</summary>
    public bool Content { get; set; } = true;
    /// <summary>Ignore the "nothing changed" cache.</summary>
    public bool Force { get; set; }
    public SemVer ManagerVersion { get; set; } = ManagerInfo.SemVersion;
    public ISongFolderSetting SongFolders { get; set; }
    public string Phase { get; set; } = "startup";
}

public enum PluginChange { None, Install, Update, Remove }

public sealed class SyncResult
{
    /// <summary>True when the cache said nothing changed and no work was done.</summary>
    public bool Unchanged { get; set; }
    public StatusReport Report { get; set; }
    public List<ModDecision> Decisions { get; set; } = new();
    /// <summary>Mods whose plugin files changed (or, when plugins were not synced, would change on restart).</summary>
    public Dictionary<string, PluginChange> PluginChanges { get; } = new(StringComparer.OrdinalIgnoreCase);
    public bool ContentChanged { get; set; }
    public int FilesWritten { get; set; }
    public int FilesDeleted { get; set; }
}

/// <summary>
/// Syncs Mods\ into BepInEx\plugins\&lt;id&gt;\ and Mods\.content\&lt;id&gt;\. Every file it writes is recorded, and it only
/// ever deletes files it recorded. Never throws (errors are logged and reported).
/// </summary>
public static class SyncEngine
{
    public static SyncResult Run(ModLayout layout, SyncOptions opt, ILog log)
    {
        opt ??= new SyncOptions();
        log ??= NullLog.Instance;
        var res = new SyncResult();
        var report = new StatusReport { ManagerVersion = opt.ManagerVersion.ToString(), GeneratedUtc = DateTime.UtcNow, Phase = opt.Phase };
        res.Report = report;
        try
        {
            Directory.CreateDirectory(layout.ModsDir);
            EnsureReadme(layout, log);

            var state = Json.Load<ManagerState>(layout.StatePath, out var stateErr);
            if (stateErr != null) { report.Messages.Add(stateErr + "; treating every mod as enabled"); log.Warn(stateErr); }
            var rec = LoadRecord(layout, report, log);
            var songSetting = opt.SongFolders ?? new SongFolderCfgFile(layout.SongLoaderConfigPath);

            var sources = ModScanner.ListSources(layout.ModsDir);
            string key = CacheKey(layout, sources, opt);
            if (opt.Plugins && opt.Content && !opt.Force && rec.CacheKey == key && File.Exists(layout.StatusPath) && RecordIntact(layout, rec, songSetting))
            {
                res.Unchanged = true;
                res.Report = Json.Load<StatusReport>(layout.StatusPath, out _);
                log.Info($"Mods unchanged ({sources.Count} source(s)); nothing to do");
                return res;
            }

            var candidates = sources.Select(ModScanner.Inspect).ToList();
            var decisions = Resolver.Resolve(candidates, state.Disabled, opt.ManagerVersion);
            res.Decisions = decisions;

            if (opt.Plugins) SyncPlugins(layout, decisions, rec, res, report, log);
            else foreach (var (id, ch) in PlanPlugins(layout, decisions, rec)) res.PluginChanges[id] = ch;

            if (opt.Content) SyncContent(layout, decisions, rec, res, report, songSetting, log);

            if (opt.Plugins) CleanBackups(layout, state, decisions, report, log);

            // report
            foreach (var d in decisions) report.Mods.Add(ToStatus(d));
            foreach (var d in decisions.Where(d => d.Status != ModStatus.Install && d.Status != ModStatus.Disabled))
                log.Warn($"Mod {d.Candidate.SourceName}: {d.Status} - {d.Reason}");
            foreach (var d in decisions.Where(d => d.Status == ModStatus.Install))
                log.Info($"Mod {d.Candidate.Manifest.Name} {d.Candidate.Manifest.Version} ({d.Candidate.Id}) active");

            rec.ManagerVersion = opt.ManagerVersion.ToString();
            if (opt.Plugins && opt.Content) rec.CacheKey = CacheKey(layout, ModScanner.ListSources(layout.ModsDir), opt);
            Json.Save(layout.InstalledPath, rec);
            Json.Save(layout.StatusPath, report);
        }
        catch (Exception e)
        {
            log.Error("Mod sync failed: " + e);
            report.Messages.Add("Mod sync failed: " + e.Message);
            try { Json.Save(layout.StatusPath, report); } catch { }
        }
        return res;
    }

    static InstalledRecord LoadRecord(ModLayout layout, StatusReport report, ILog log)
    {
        var rec = Json.Load<InstalledRecord>(layout.InstalledPath, out var err);
        if (err != null)
        {
            // Without the record the manager cannot tell its files from anyone else's: keep the broken file for
            // inspection and start fresh (existing plugin folders are then treated as foreign and left alone).
            log.Error(err);
            report.Messages.Add(err + "; previously installed files are left in place");
            try { File.Copy(layout.InstalledPath, layout.InstalledPath + ".corrupt", true); } catch { }
        }
        rec.Mods = new Dictionary<string, InstalledMod>(rec.Mods ?? new(), StringComparer.OrdinalIgnoreCase);
        rec.ManagedSongFolders ??= new();
        rec.OwnedPluginDirs ??= new();
        return rec;
    }

    static string CacheKey(ModLayout layout, List<string> sources, SyncOptions opt)
    {
        var sb = new StringBuilder();
        sb.Append(opt.ManagerVersion).Append('|');
        foreach (var s in sources) sb.Append(Path.GetFileName(s)).Append('=').Append(ModScanner.Fingerprint(s)).Append('|');
        try { if (File.Exists(layout.StatePath)) sb.Append(File.ReadAllText(layout.StatePath)); } catch { }
        return ModScanner.Hash(sb.ToString());
    }

    /// <summary>Every recorded file still exists and the loader still has our song folders.</summary>
    static bool RecordIntact(ModLayout layout, InstalledRecord rec, ISongFolderSetting songs)
    {
        foreach (var m in rec.Mods.Values)
        {
            foreach (var f in m.PluginFiles) if (!File.Exists(Path.Combine(layout.PluginsDir, f))) return false;
            foreach (var f in m.ContentFiles) if (!File.Exists(Path.Combine(layout.GameDir, f))) return false;
        }
        if (rec.ManagedSongFolders.Count > 0)
        {
            string cur;
            try { cur = songs.Get() ?? ""; } catch { return false; }
            var have = SplitFolders(cur);
            if (rec.ManagedSongFolders.Any(f => !have.Any(h => FileUtil.SamePath(h, f)))) return false;
        }
        return true;
    }

    // ------------------------------------------------------------------ plugins

    /// <summary>What would happen to each mod's plugin files if plugins were synced now.</summary>
    public static Dictionary<string, PluginChange> PlanPlugins(ModLayout layout, List<ModDecision> decisions, InstalledRecord rec)
    {
        var plan = new Dictionary<string, PluginChange>(StringComparer.OrdinalIgnoreCase);
        var want = decisions.Where(d => d.Status == ModStatus.Install && d.Candidate.PluginFiles.Count > 0).ToDictionary(d => d.Candidate.Id, StringComparer.OrdinalIgnoreCase);
        foreach (var (id, m) in rec.Mods)
            if (m.PluginFiles.Count > 0 && !want.ContainsKey(id)) plan[id] = PluginChange.Remove;
        foreach (var (id, d) in want)
        {
            rec.Mods.TryGetValue(id, out var m);
            if (m == null || m.PluginFiles.Count == 0) plan[id] = PluginChange.Install;
            else if (m.PluginFingerprint != d.Candidate.Fingerprint || m.Version != d.Candidate.Manifest.Version.ToString() ||
                     m.PluginFiles.Any(f => !File.Exists(Path.Combine(layout.PluginsDir, f))))
                plan[id] = PluginChange.Update;
        }
        return plan;
    }

    static void SyncPlugins(ModLayout layout, List<ModDecision> decisions, InstalledRecord rec, SyncResult res, StatusReport report, ILog log)
    {
        var plan = PlanPlugins(layout, decisions, rec);
        var byId = decisions.Where(d => d.Status == ModStatus.Install).ToDictionary(d => d.Candidate.Id, StringComparer.OrdinalIgnoreCase);

        foreach (var (id, change) in plan.Where(p => p.Value == PluginChange.Remove).ToList())
        {
            var m = rec.Mods[id];
            res.FilesDeleted += DeleteRecorded(layout.PluginsDir, m.PluginFiles, log);
            m.PluginFiles.Clear();
            m.PluginFingerprint = null;
            if (m.ContentFiles.Count == 0 && m.AppliedConfig.Count == 0) rec.Mods.Remove(id);
            if (!Directory.Exists(layout.ModPluginDir(id))) rec.OwnedPluginDirs.RemoveAll(x => string.Equals(x, id, StringComparison.OrdinalIgnoreCase));
            log.Info($"Uninstalled plugin files of {id}");
            res.PluginChanges[id] = PluginChange.Remove;
        }

        foreach (var (id, change) in plan.Where(p => p.Value != PluginChange.Remove))
        {
            var d = byId[id];
            var c = d.Candidate;
            rec.Mods.TryGetValue(id, out var m);
            var dir = layout.ModPluginDir(c.Id);
            bool owned = rec.OwnedPluginDirs.Contains(c.Id, StringComparer.OrdinalIgnoreCase);
            if (!owned && (m == null || m.PluginFiles.Count == 0) && Directory.Exists(dir) && Directory.EnumerateFileSystemEntries(dir).Any())
            {
                d.Status = ModStatus.Error;
                d.Reason = $"BepInEx\\plugins\\{c.Id} already exists and was not installed by the mod manager; move it away (or remove the other copy of this mod) and restart";
                continue;
            }
            if (m == null) { m = new InstalledMod { Id = c.Id }; rec.Mods[c.Id] = m; }
            if (!owned) rec.OwnedPluginDirs.Add(c.Id);
            var written = new List<string>();
            try
            {
                using var pkg = c.Kind == SourceKind.LoosePlugin ? null : OpenPackage(c);
                foreach (var (target, source) in c.PluginFiles)
                {
                    var dst = Path.Combine(dir, target.Replace('/', Path.DirectorySeparatorChar));
                    if (!FileUtil.IsUnder(dst, layout.PluginsDir)) throw new IOException("unsafe path " + target);
                    Directory.CreateDirectory(Path.GetDirectoryName(dst));
                    var tmp = dst + ".bpmm-tmp";
                    if (pkg == null) File.Copy(c.SourcePath, tmp, true);
                    else using (var src = pkg.Open(source)) using (var o = File.Create(tmp)) src.CopyTo(o);
                    File.Move(tmp, dst, true);
                    written.Add(Path.GetRelativePath(layout.PluginsDir, dst));
                    res.FilesWritten++;
                }
                // files of the previous version that the new one no longer has
                var stale = m.PluginFiles.Where(f => !written.Contains(f, StringComparer.OrdinalIgnoreCase)).ToList();
                res.FilesDeleted += DeleteRecorded(layout.PluginsDir, stale, log);
                m.PluginFiles = written;
                m.PluginFingerprint = c.Fingerprint;
                m.Version = c.Manifest.Version.ToString();
                m.Source = c.SourceName;
                res.PluginChanges[id] = change;
                log.Info($"{(change == PluginChange.Install ? "Installed" : "Updated")} {c.Manifest.Name} {c.Manifest.Version} -> BepInEx\\plugins\\{c.Id}");
            }
            catch (Exception e)
            {
                // keep track of everything that may be on disk so a later sync can clean it up
                m.PluginFiles = m.PluginFiles.Union(written, StringComparer.OrdinalIgnoreCase).ToList();
                m.PluginFingerprint = null;
                d.Status = ModStatus.Error;
                d.Reason = "install failed: " + e.Message;
                log.Error($"Installing {c.Id} failed: {e}");
            }
        }

        WarnForeignDuplicates(layout, rec, report);
    }

    static ModPackage OpenPackage(ModCandidate c) =>
        c.Kind == SourceKind.Zip ? ModPackage.OpenZip(c.SourcePath) : ModPackage.OpenFolder(c.SourcePath);

    /// <summary>Deletes recorded files (relative to <paramref name="root"/>) and prunes empty folders. Returns the count deleted.</summary>
    static int DeleteRecorded(string root, IEnumerable<string> files, ILog log)
    {
        int n = 0;
        foreach (var rel in files.ToList())
        {
            var p = Path.Combine(root, rel);
            if (!FileUtil.IsUnder(p, root)) continue;
            try
            {
                if (File.Exists(p)) { File.Delete(p); n++; }
                FileUtil.PruneEmptyDirs(Path.GetDirectoryName(p), root);
            }
            catch (Exception e) { log.Warn($"Could not delete {p}: {e.Message}"); }
        }
        return n;
    }

    /// <summary>Warns when a managed plugin dll also exists in a folder the manager does not own (e.g. a manual install).</summary>
    static void WarnForeignDuplicates(ModLayout layout, InstalledRecord rec, StatusReport report)
    {
        try
        {
            var ours = new HashSet<string>(rec.Mods.Values.SelectMany(m => m.PluginFiles).Select(f => Path.Combine(layout.PluginsDir, f)), StringComparer.OrdinalIgnoreCase);
            var ourNames = ours.Where(f => f.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)).GroupBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            if (ourNames.Count == 0 || !Directory.Exists(layout.PluginsDir)) return;
            foreach (var f in Directory.EnumerateFiles(layout.PluginsDir, "*.dll", SearchOption.AllDirectories))
            {
                if (ours.Contains(f)) continue;
                if (ourNames.TryGetValue(Path.GetFileName(f), out var mine))
                    report.Messages.Add($"{Path.GetRelativePath(layout.PluginsDir, f)} is also installed outside the mod manager (managed copy: {Path.GetRelativePath(layout.PluginsDir, mine)}); remove the old copy so BepInEx loads only one");
            }
        }
        catch { }
    }

    // ------------------------------------------------------------------ content

    static void SyncContent(ModLayout layout, List<ModDecision> decisions, InstalledRecord rec, SyncResult res, StatusReport report, ISongFolderSetting songs, ILog log)
    {
        var want = decisions.Where(d => d.Status == ModStatus.Install).ToDictionary(d => d.Candidate.Id, StringComparer.OrdinalIgnoreCase);

        // remove content of mods no longer installed (or whose new version has no file content)
        foreach (var (id, m) in rec.Mods.ToList())
        {
            if (m.ContentFiles.Count == 0) continue;
            if (want.TryGetValue(id, out var d) && d.Candidate.Manifest.Content.ContainsKey("songs")) continue;
            res.FilesDeleted += DeleteRecorded(layout.GameDir, m.ContentFiles, log);
            m.ContentFiles.Clear();
            m.ContentFingerprint = null;
            res.ContentChanged = true;
            log.Info($"Removed content of {id}");
            if (m.PluginFiles.Count == 0 && !want.ContainsKey(id)) rec.Mods.Remove(id);
        }

        foreach (var d in want.Values.Where(d => d.Candidate.Manifest.HasContent))
        {
            var c = d.Candidate;
            if (!rec.Mods.TryGetValue(c.Id, out var m)) { m = new InstalledMod { Id = c.Id, Version = c.Manifest.Version.ToString(), Source = c.SourceName }; rec.Mods[c.Id] = m; }
            try
            {
                using var pkg = OpenPackage(c);
                if (c.Manifest.Content.TryGetValue("songs", out var songsDir))
                {
                    bool same = m.ContentFingerprint == c.Fingerprint && m.ContentFiles.All(f => File.Exists(Path.Combine(layout.GameDir, f)));
                    if (!same)
                    {
                        var target = layout.ModContentDir(c.Id, "songs");
                        var written = new List<string>();
                        try
                        {
                            foreach (var f in pkg.FilesUnder(songsDir))
                            {
                                var rel = songsDir.Length == 0 ? f : f.Substring(songsDir.Length + 1);
                                if (songsDir.Length == 0 && rel.Equals(ModManifest.FileName, StringComparison.OrdinalIgnoreCase)) continue;
                                var dst = Path.Combine(target, rel.Replace('/', Path.DirectorySeparatorChar));
                                if (!FileUtil.IsUnder(dst, layout.ContentDir)) continue;
                                Directory.CreateDirectory(Path.GetDirectoryName(dst));
                                using (var src = pkg.Open(f)) using (var o = File.Create(dst)) src.CopyTo(o);
                                written.Add(Path.GetRelativePath(layout.GameDir, dst));
                                res.FilesWritten++;
                            }
                        }
                        finally
                        {
                            var stale = m.ContentFiles.Where(x => !written.Contains(x, StringComparer.OrdinalIgnoreCase)).ToList();
                            res.FilesDeleted += DeleteRecorded(layout.GameDir, stale, log);
                            m.ContentFiles = written;
                        }
                        m.ContentFingerprint = c.Fingerprint;
                        res.ContentChanged = true;
                        log.Info($"Installed {c.SongCount} song(s) from {c.Manifest.Name}");
                    }
                }
                if (c.Manifest.Content.TryGetValue("config", out var cfgDir))
                    ApplyConfigDefaults(layout, pkg, cfgDir, m, c, log);
                if (m.PluginFiles.Count == 0) { m.Version = c.Manifest.Version.ToString(); m.Source = c.SourceName; }
            }
            catch (Exception e)
            {
                m.ContentFingerprint = null;
                d.Status = ModStatus.Error;
                d.Reason = "content install failed: " + e.Message;
                log.Error($"Installing content of {c.Id} failed: {e}");
            }
        }

        // the loader's extra song folders: ours replaced, the user's own entries kept
        var folders = want.Values.Where(d => d.Status == ModStatus.Install && d.Candidate.Manifest.Content.ContainsKey("songs"))
                          .OrderBy(d => d.Candidate.Id, StringComparer.OrdinalIgnoreCase)
                          .Select(d => layout.ModContentDir(d.Candidate.Id, "songs")).ToList();
        try
        {
            var cur = songs.Get() ?? "";
            var user = SplitFolders(cur).Where(f => !rec.ManagedSongFolders.Any(o => FileUtil.SamePath(o, f)) && !folders.Any(o => FileUtil.SamePath(o, f))).ToList();
            var value = string.Join(";", user.Concat(folders));
            if (value != cur && !(value.Length == 0 && cur.Trim().Length == 0))
            {
                songs.Set(value);
                res.ContentChanged = true;
                log.Info($"Song loader {ManagerInfo.SongFoldersKey} = {value}");
            }
            rec.ManagedSongFolders = folders;
        }
        catch (Exception e)
        {
            log.Error("Could not update the song loader's song folders: " + e.Message);
            report.Messages.Add("Could not update the song loader's song folders: " + e.Message);
        }
    }

    public static List<string> SplitFolders(string value) =>
        (value ?? "").Split(';').Select(s => s.Trim()).Where(s => s.Length > 0).ToList();

    /// <summary>
    /// Merges a mod's default .cfg values into BepInEx\config: a key is set only when the user has not set it
    /// (missing, or still equal to the plugin's documented default), and each key is considered once per mod.
    /// </summary>
    static void ApplyConfigDefaults(ModLayout layout, ModPackage pkg, string cfgDir, InstalledMod m, ModCandidate c, ILog log)
    {
        foreach (var f in pkg.FilesUnder(cfgDir).Where(f => f.EndsWith(".cfg", StringComparison.OrdinalIgnoreCase)))
        {
            var fileName = Path.GetFileName(f);
            var target = Path.Combine(layout.ConfigDir, fileName);
            var src = CfgText.Parse(pkg.ReadText(f));
            var dst = CfgText.Load(target);
            bool dirty = false;
            foreach (var (sec, key, val) in src.Entries())
            {
                var tag = $"{fileName}|{sec}|{key}";
                if (m.AppliedConfig.Contains(tag, StringComparer.OrdinalIgnoreCase)) continue;
                m.AppliedConfig.Add(tag);
                bool has = dst.TryGet(sec, key, out var cur);
                if (has)
                {
                    var def = dst.DefaultValueComment(sec, key);
                    if (def == null || cur != def || cur == val) continue;   // the user (or nobody) changed it: leave it
                }
                dst.Set(sec, key, val);
                dirty = true;
                log.Info($"{c.Id}: default {fileName} [{sec}] {key} = {val}");
            }
            if (dirty) dst.Save(target);
        }
    }

    // ------------------------------------------------------------------ backups, report, readme

    static void CleanBackups(ModLayout layout, ManagerState state, List<ModDecision> decisions, StatusReport report, ILog log)
    {
        if (state.PendingBackups == null || state.PendingBackups.Count == 0) return;
        bool changed = false;
        foreach (var b in state.PendingBackups.ToList())
        {
            var d = decisions.FirstOrDefault(x => x.Status == ModStatus.Install && string.Equals(x.Candidate.Id, b.Id, StringComparison.OrdinalIgnoreCase));
            if (d == null) continue;   // not (yet) installed successfully: keep the backup
            try
            {
                if (b.Path != null && b.Path.EndsWith(".bak", StringComparison.OrdinalIgnoreCase) && FileUtil.IsUnder(b.Path, layout.ModsDir) && File.Exists(b.Path))
                {
                    File.Delete(b.Path);
                    log.Info($"Update of {b.Id} installed; removed backup {Path.GetFileName(b.Path)}");
                }
                state.PendingBackups.Remove(b);
                changed = true;
            }
            catch (Exception e) { log.Warn($"Could not remove backup {b.Path}: {e.Message}"); }
        }
        if (changed) Json.Save(layout.StatePath, state);
    }

    public static StatusMod ToStatus(ModDecision d)
    {
        var c = d.Candidate; var m = c.Manifest;
        var s = new StatusMod
        {
            Id = c.DisplayId,
            Name = c.DisplayName,
            Version = m?.Version?.ToString(),
            Author = m?.Author,
            Description = m?.Description,
            Website = m?.Website,
            Github = m?.UpdatesGithub,
            Source = c.SourceName,
            Kind = c.Kind.ToString(),
            Status = d.Status.ToString(),
            Reason = d.Reason,
        };
        foreach (var md in d.MissingDeps) s.MissingDeps.Add(new StatusDep { Id = md.Id, Range = md.Range, Problem = md.Problem.ToString(), Found = md.Found });
        if (m != null)
        {
            foreach (var (k, v) in m.Dependencies) s.Dependencies[k] = v.Text;
            s.Content.AddRange(m.Content.Keys);
        }
        s.Warnings.AddRange(c.Warnings);
        s.Warnings.AddRange(c.Errors.Skip(d.Status == ModStatus.Error ? 1 : 0));
        s.PluginFiles.AddRange(c.PluginFiles.Select(p => p.Target));
        return s;
    }

    public static string ReadmeText()
    {
        try
        {
            using var s = typeof(SyncEngine).Assembly.GetManifestResourceStream("Mods-README.txt");
            if (s != null) using (var r = new StreamReader(s)) return r.ReadToEnd();
        }
        catch { }
        return "Drop mod zips here, then start the game.\r\n";
    }

    static void EnsureReadme(ModLayout layout, ILog log)
    {
        var p = Path.Combine(layout.ModsDir, "README.txt");
        if (File.Exists(p)) return;
        try { File.WriteAllText(p, ReadmeText()); } catch (Exception e) { log.Warn("Could not write Mods\\README.txt: " + e.Message); }
    }
}
