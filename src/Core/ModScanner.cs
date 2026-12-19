using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace BackstagePass.ModManager.Core;

/// <summary>One entry in Mods\ (or a zip being inspected): its manifest, or why it could not be read.</summary>
public sealed class ModCandidate
{
    public string SourcePath { get; set; }
    public string SourceName => Path.GetFileName(SourcePath.TrimEnd('\\', '/'));
    public SourceKind Kind { get; set; }
    public ModManifest Manifest { get; set; }
    public List<string> Errors { get; } = new();
    public List<string> Warnings { get; } = new();
    /// <summary>Cheap change detector (sizes + modification times).</summary>
    public string Fingerprint { get; set; }
    public DateTime LastWriteUtc { get; set; }
    /// <summary>Files that will be installed into BepInEx\plugins\&lt;id&gt;\ (target relative path -> package path).</summary>
    public List<(string Target, string Source)> PluginFiles { get; } = new();
    /// <summary>Number of song folders (song.ini files) in the songs content, for display.</summary>
    public int SongCount { get; set; }

    public bool Valid => Manifest != null && Errors.Count == 0;
    public string Id => Manifest?.Id;
    /// <summary>Id if known, else the file name (for reports about unreadable mods).</summary>
    public string DisplayId => Manifest?.Id ?? SourceName;
    public string DisplayName => Manifest?.Name ?? SourceName;

    public string Summary()
    {
        if (Manifest == null) return SourceName;
        var parts = new List<string>();
        if (PluginFiles.Count > 0) parts.Add($"{PluginFiles.Count(p => p.Target.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))} plugin dll(s)");
        if (Manifest.Content.ContainsKey("songs")) parts.Add($"{SongCount} song(s)");
        if (Manifest.Content.ContainsKey("config")) parts.Add("default settings");
        foreach (var k in Manifest.UnknownContent.Keys) parts.Add($"{k} (unsupported)");
        return parts.Count == 0 ? "nothing to install" : string.Join(", ", parts);
    }
}

public static class ModScanner
{
    /// <summary>Entries in Mods\ that are never treated as mods.</summary>
    public static bool IsIgnoredName(string name) =>
        name.StartsWith(".", StringComparison.Ordinal) || name.StartsWith("_", StringComparison.Ordinal) ||
        name.EndsWith(".bak", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".txt", StringComparison.OrdinalIgnoreCase) ||
        name.EndsWith(".md", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase) ||
        name.EndsWith(".part", StringComparison.OrdinalIgnoreCase) || name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("Thumbs.db", StringComparison.OrdinalIgnoreCase);

    /// <summary>The top-level entries of Mods\ that are mod sources (zips, folders, loose dlls) plus unknown files (reported).</summary>
    public static List<string> ListSources(string modsDir)
    {
        var list = new List<string>();
        if (!Directory.Exists(modsDir)) return list;
        foreach (var e in Directory.EnumerateFileSystemEntries(modsDir))
        {
            var name = Path.GetFileName(e);
            if (IsIgnoredName(name)) continue;
            list.Add(e);
        }
        list.Sort(StringComparer.OrdinalIgnoreCase);
        return list;
    }

    /// <summary>Fingerprint of a source without opening it: size + mtime (folders: every file's relative path, size, mtime).</summary>
    public static string Fingerprint(string path)
    {
        if (File.Exists(path))
        {
            var fi = new FileInfo(path);
            return $"f:{fi.Length}:{fi.LastWriteTimeUtc.Ticks}";
        }
        if (Directory.Exists(path))
        {
            var sb = new StringBuilder();
            foreach (var f in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories).OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
            {
                var fi = new FileInfo(f);
                sb.Append(Path.GetRelativePath(path, f)).Append(':').Append(fi.Length).Append(':').Append(fi.LastWriteTimeUtc.Ticks).Append('|');
            }
            return "d:" + Hash(sb.ToString());
        }
        return "missing";
    }

    public static string Hash(string s)
    {
        using var sha = SHA256.Create();
        return Convert.ToHexString(sha.ComputeHash(Encoding.UTF8.GetBytes(s))).Substring(0, 32);
    }

    public static List<ModCandidate> Scan(string modsDir) => ListSources(modsDir).Select(Inspect).ToList();

    /// <summary>Reads and validates one mod source (zip, folder or loose .dll). Never throws.</summary>
    public static ModCandidate Inspect(string path)
    {
        var c = new ModCandidate { SourcePath = path };
        try
        {
            c.Fingerprint = Fingerprint(path);
            if (Directory.Exists(path))
            {
                c.Kind = SourceKind.Folder;
                c.LastWriteUtc = Directory.GetLastWriteTimeUtc(path);
                if (!File.Exists(Path.Combine(path, ModManifest.FileName)))
                {
                    c.Errors.Add($"folder has no {ModManifest.FileName} (put the mod's zip here, or a folder with {ModManifest.FileName} at its top)");
                    return c;
                }
                using var pkg = ModPackage.OpenFolder(path);
                ReadPackage(c, pkg);
                return c;
            }
            if (!File.Exists(path)) { c.Errors.Add("file not found"); return c; }
            c.LastWriteUtc = File.GetLastWriteTimeUtc(path);
            var ext = Path.GetExtension(path).ToLowerInvariant();
            if (ext == ".zip")
            {
                c.Kind = SourceKind.Zip;
                ModPackage pkg;
                try { pkg = ModPackage.OpenZip(path); }
                catch (Exception e) when (e is InvalidDataException || e is IOException || e is UnauthorizedAccessException)
                {
                    c.Errors.Add("cannot read the zip (damaged or incomplete download?): " + e.Message);
                    return c;
                }
                using (pkg)
                {
                    if (!pkg.HasFile(ModManifest.FileName))
                    {
                        c.Errors.Add($"not a mod zip: no {ModManifest.FileName} inside");
                        return c;
                    }
                    ReadPackage(c, pkg);
                }
                return c;
            }
            if (ext == ".dll")
            {
                c.Kind = SourceKind.LoosePlugin;
                SemVer ver = SemVer.Zero;
                try
                {
                    var fvi = FileVersionInfo.GetVersionInfo(path);
                    var s = fvi.ProductVersion ?? fvi.FileVersion;
                    if (s != null && SemVer.TryParse(s.Split(' ', '+')[0], out var v, loose: true)) ver = v;
                }
                catch { }
                c.Manifest = ModManifest.ForLoosePlugin(Path.GetFileName(path), ver);
                c.PluginFiles.Add((Path.GetFileName(path), Path.GetFileName(path)));
                return c;
            }
            c.Errors.Add($"not a mod (expected a .zip with {ModManifest.FileName}, a mod folder or a plugin .dll)");
        }
        catch (Exception e) { c.Errors.Add("could not read: " + e.Message); }
        return c;
    }

    static void ReadPackage(ModCandidate c, ModPackage pkg)
    {
        string json;
        try { json = pkg.ReadText(ModManifest.FileName); }
        catch (Exception e) when (e is InvalidDataException || e is IOException) { c.Errors.Add($"cannot read {ModManifest.FileName}: {e.Message}"); return; }
        var m = ModManifest.Parse(json, c.Errors, c.Warnings);
        if (m == null) return;
        c.Manifest = m;

        // plugins: every listed path must exist; folders are copied with their structure, files by name
        var targets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in m.Plugins)
        {
            if (entry.EndsWith("/"))
            {
                var dir = entry.TrimEnd('/');
                var files = pkg.FilesUnder(dir).ToList();
                if (files.Count == 0) { c.Errors.Add($"'plugins' folder \"{entry}\" is missing or empty in the mod"); continue; }
                foreach (var f in files) AddTarget(c, targets, f.Substring(dir.Length + 1), f);
            }
            else if (pkg.HasFile(entry)) AddTarget(c, targets, entry.Contains('/') ? entry.Substring(entry.LastIndexOf('/') + 1) : entry, entry);
            else if (pkg.FilesUnder(entry).Any())
            {
                foreach (var f in pkg.FilesUnder(entry)) AddTarget(c, targets, f.Substring(entry.Length + 1), f);
            }
            else c.Errors.Add($"plugin file \"{entry}\" listed in {ModManifest.FileName} is not in the mod");
        }
        if (m.Plugins.Count > 0 && c.PluginFiles.Count > 0 && !c.PluginFiles.Any(p => p.Target.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)))
            c.Warnings.Add("'plugins' lists no .dll file");

        foreach (var (type, dir) in m.Content)
        {
            var files = pkg.FilesUnder(dir).Where(f => !f.Equals(ModManifest.FileName, StringComparison.OrdinalIgnoreCase)).ToList();
            if (files.Count == 0) { c.Errors.Add($"content '{type}' folder \"{dir}\" is missing or empty in the mod"); continue; }
            if (type == "songs")
            {
                c.SongCount = files.Count(f => f.EndsWith("/song.ini", StringComparison.OrdinalIgnoreCase) || f.Equals("song.ini", StringComparison.OrdinalIgnoreCase));
                if (c.SongCount == 0) c.Warnings.Add($"songs folder \"{dir}\" contains no song.ini");
            }
            else if (type == "config" && !files.Any(f => f.EndsWith(".cfg", StringComparison.OrdinalIgnoreCase)))
                c.Warnings.Add($"config folder \"{dir}\" contains no .cfg file");
        }
    }

    static void AddTarget(ModCandidate c, HashSet<string> targets, string target, string source)
    {
        if (!targets.Add(target)) { c.Errors.Add($"two plugin files would install as \"{target}\""); return; }
        c.PluginFiles.Add((target, source));
    }

    /// <summary>Reads only the manifest of a zip (for update downloads). Null if the zip is not a valid mod.</summary>
    public static ModManifest ReadZipManifest(string zipPath, List<string> errors)
    {
        var c = Inspect(zipPath);
        errors.AddRange(c.Errors);
        return c.Valid ? c.Manifest : null;
    }
}
