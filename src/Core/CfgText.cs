using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace BackstagePass.ModManager.Core;

/// <summary>
/// Minimal line-preserving editor for BepInEx .cfg files (<c>[Section]</c>, <c>Key = Value</c>, <c>#</c> comments).
/// Used where the owning plugin is not loaded (preloader) or for files the manager does not own.
/// </summary>
public sealed class CfgText
{
    readonly List<string> _lines;

    CfgText(List<string> lines) { _lines = lines; }

    public static CfgText Parse(string text)
    {
        var l = (text ?? "").Replace("\r\n", "\n").Split('\n').ToList();
        if (l.Count > 0 && l[^1].Length == 0) l.RemoveAt(l.Count - 1);
        return new CfgText(l);
    }

    public static CfgText Load(string path) => File.Exists(path) ? Parse(File.ReadAllText(path)) : Parse("");

    public override string ToString() => string.Join(Environment.NewLine, _lines) + Environment.NewLine;

    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        FileUtil.WriteAllTextAtomic(path, ToString());
    }

    static string SectionOf(string line)
    {
        var t = line.Trim();
        return t.Length > 2 && t[0] == '[' && t[^1] == ']' ? t.Substring(1, t.Length - 2).Trim() : null;
    }

    static bool KeyOf(string line, out string key, out string value)
    {
        key = value = null;
        var t = line.TrimStart();
        if (t.Length == 0 || t[0] == '#' || t[0] == ';' || t[0] == '[') return false;
        int eq = t.IndexOf('=');
        if (eq <= 0) return false;
        key = t.Substring(0, eq).Trim();
        value = t.Substring(eq + 1).Trim();
        return true;
    }

    /// <summary>All (section, key, value) entries in file order.</summary>
    public IEnumerable<(string Section, string Key, string Value)> Entries()
    {
        string sec = "";
        foreach (var l in _lines)
        {
            var s = SectionOf(l);
            if (s != null) { sec = s; continue; }
            if (KeyOf(l, out var k, out var v)) yield return (sec, k, v);
        }
    }

    int Find(string section, string key)
    {
        string sec = "";
        for (int i = 0; i < _lines.Count; i++)
        {
            var s = SectionOf(_lines[i]);
            if (s != null) { sec = s; continue; }
            if (string.Equals(sec, section, StringComparison.OrdinalIgnoreCase) && KeyOf(_lines[i], out var k, out _) && string.Equals(k, key, StringComparison.OrdinalIgnoreCase))
                return i;
        }
        return -1;
    }

    public bool TryGet(string section, string key, out string value)
    {
        value = null;
        int i = Find(section, key);
        if (i < 0) return false;
        KeyOf(_lines[i], out _, out value);
        return true;
    }

    /// <summary>The "# Default value: X" comment BepInEx writes above an entry, or null.</summary>
    public string DefaultValueComment(string section, string key)
    {
        int i = Find(section, key);
        for (int j = i - 1; j >= 0; j--)
        {
            var t = _lines[j].Trim();
            if (!t.StartsWith("#", StringComparison.Ordinal)) break;
            const string tag = "# Default value:";
            if (t.StartsWith(tag, StringComparison.OrdinalIgnoreCase)) return t.Substring(tag.Length).Trim();
        }
        return null;
    }

    /// <summary>Sets a value: replaces the existing line, or appends it to the section (creating the section if needed).</summary>
    public void Set(string section, string key, string value)
    {
        int i = Find(section, key);
        if (i >= 0) { _lines[i] = $"{key} = {value}"; return; }
        int secLine = -1;
        for (int j = 0; j < _lines.Count; j++)
            if (string.Equals(SectionOf(_lines[j]), section, StringComparison.OrdinalIgnoreCase)) { secLine = j; break; }
        if (secLine < 0)
        {
            while (_lines.Count > 0 && _lines[^1].Trim().Length == 0) _lines.RemoveAt(_lines.Count - 1);
            if (_lines.Count > 0) _lines.Add("");
            _lines.Add($"[{section}]");
            _lines.Add("");
            _lines.Add($"{key} = {value}");
            return;
        }
        // end of the section = before the next section header, skipping trailing blank lines
        int end = secLine + 1;
        while (end < _lines.Count && SectionOf(_lines[end]) == null) end++;
        int insert = end;
        while (insert > secLine + 1 && _lines[insert - 1].Trim().Length == 0) insert--;
        _lines.Insert(insert, $"{key} = {value}");
        if (insert == secLine + 1) _lines.Insert(insert, "");   // keep "[Section]" + blank line style
    }
}

public static class FileUtil
{
    public static void WriteAllTextAtomic(string path, string text)
    {
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, text);
        File.Move(tmp, path, true);
    }

    /// <summary>Normalized full path for comparisons.</summary>
    public static string Norm(string p)
    {
        try { return Path.GetFullPath(p).TrimEnd('\\', '/'); } catch { return (p ?? "").TrimEnd('\\', '/'); }
    }

    public static bool SamePath(string a, string b) => string.Equals(Norm(a), Norm(b), StringComparison.OrdinalIgnoreCase);

    /// <summary>True if <paramref name="path"/> is inside <paramref name="dir"/>.</summary>
    public static bool IsUnder(string path, string dir)
    {
        var p = Norm(path); var d = Norm(dir) + Path.DirectorySeparatorChar;
        return p.StartsWith(d, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Deletes empty folders from <paramref name="dir"/> upwards, stopping at <paramref name="stopAt"/> (exclusive).</summary>
    public static void PruneEmptyDirs(string dir, string stopAt)
    {
        try
        {
            while (dir != null && IsUnder(dir, stopAt) && Directory.Exists(dir) && !Directory.EnumerateFileSystemEntries(dir).Any())
            {
                Directory.Delete(dir);
                dir = Path.GetDirectoryName(dir);
            }
        }
        catch { }
    }

    /// <summary>A free path: "name.ext", "name (2).ext", ...</summary>
    public static string FreePath(string dir, string fileName)
    {
        var p = Path.Combine(dir, fileName);
        if (!File.Exists(p) && !Directory.Exists(p)) return p;
        var stem = Path.GetFileNameWithoutExtension(fileName); var ext = Path.GetExtension(fileName);
        for (int i = 2; ; i++)
        {
            p = Path.Combine(dir, $"{stem} ({i}){ext}");
            if (!File.Exists(p) && !Directory.Exists(p)) return p;
        }
    }
}
