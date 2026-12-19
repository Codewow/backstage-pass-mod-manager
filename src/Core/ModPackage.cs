using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;

namespace BackstagePass.ModManager.Core;

public enum SourceKind { Zip, Folder, LoosePlugin }

/// <summary>Read-only view of a mod's files (a zip or a folder), keyed by normalized package path.</summary>
public abstract class ModPackage : IDisposable
{
    /// <summary>Normalized relative file paths (forward slashes), relative to the package root (where backstage-mod.json is).</summary>
    public abstract IReadOnlyList<string> Files { get; }
    public abstract Stream Open(string path);
    public virtual void Dispose() { }

    public bool HasFile(string path) => Files.Contains(path, StringComparer.OrdinalIgnoreCase);

    public string ReadText(string path)
    {
        using var s = Open(path);
        using var r = new StreamReader(s);
        return r.ReadToEnd();
    }

    /// <summary>Files under a folder (path without trailing slash; "" = everything).</summary>
    public IEnumerable<string> FilesUnder(string folder)
    {
        if (string.IsNullOrEmpty(folder)) return Files;
        var prefix = folder.TrimEnd('/') + "/";
        return Files.Where(f => f.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Opens a zip. The manifest may sit at the zip root or inside a single top-level folder
    /// (people often zip the folder itself); that folder then becomes the package root.
    /// </summary>
    public static ModPackage OpenZip(string zipPath) => new ZipPackage(zipPath);
    public static ModPackage OpenFolder(string dir) => new FolderPackage(dir);

    sealed class ZipPackage : ModPackage
    {
        readonly ZipArchive _zip;
        readonly FileStream _fs;
        readonly Dictionary<string, ZipArchiveEntry> _map = new(StringComparer.OrdinalIgnoreCase);
        readonly List<string> _files = new();
        public override IReadOnlyList<string> Files => _files;

        public ZipPackage(string path)
        {
            _fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            try
            {
                _zip = new ZipArchive(_fs, ZipArchiveMode.Read);
                var all = new List<(string Path, ZipArchiveEntry E)>();
                foreach (var e in _zip.Entries)
                {
                    if (e.FullName.EndsWith("/") || e.FullName.EndsWith("\\")) continue;   // directory entry
                    var n = PackagePath.Normalize(e.FullName, out _);
                    if (n == null) continue;    // unsafe or odd path: never exposed, never extracted
                    all.Add((n, e));
                }
                string prefix = "";
                if (!all.Any(a => a.Path.Equals(ModManifest.FileName, StringComparison.OrdinalIgnoreCase)))
                {
                    var tops = all.Select(a => a.Path.Contains('/') ? a.Path.Substring(0, a.Path.IndexOf('/')) : null).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                    if (tops.Count == 1 && tops[0] != null && all.Any(a => a.Path.Equals(tops[0] + "/" + ModManifest.FileName, StringComparison.OrdinalIgnoreCase)))
                        prefix = tops[0] + "/";
                }
                foreach (var (p, e) in all)
                {
                    if (!p.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
                    var rel = p.Substring(prefix.Length);
                    if (_map.ContainsKey(rel)) continue;
                    _map[rel] = e;
                    _files.Add(rel);
                }
            }
            catch { _fs.Dispose(); throw; }
        }

        public override Stream Open(string path) =>
            _map.TryGetValue(path, out var e) ? e.Open() : throw new FileNotFoundException("not in the mod zip: " + path);

        public override void Dispose() { _zip?.Dispose(); _fs.Dispose(); }
    }

    sealed class FolderPackage : ModPackage
    {
        readonly string _dir;
        readonly List<string> _files;
        public override IReadOnlyList<string> Files => _files;

        public FolderPackage(string dir)
        {
            _dir = Path.GetFullPath(dir);
            _files = Directory.EnumerateFiles(_dir, "*", SearchOption.AllDirectories)
                .Select(f => Path.GetRelativePath(_dir, f).Replace('\\', '/'))
                .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        public override Stream Open(string path)
        {
            var full = Path.GetFullPath(Path.Combine(_dir, path.Replace('/', Path.DirectorySeparatorChar)));
            if (!full.StartsWith(_dir, StringComparison.OrdinalIgnoreCase)) throw new IOException("path escapes the mod folder: " + path);
            return new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        }
    }
}
