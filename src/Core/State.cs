using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace BackstagePass.ModManager.Core;

public interface ILog
{
    void Info(string m);
    void Warn(string m);
    void Error(string m);
}

public sealed class NullLog : ILog
{
    public static readonly NullLog Instance = new();
    public void Info(string m) { }
    public void Warn(string m) { }
    public void Error(string m) { }
}

public static class ManagerInfo
{
    public const string Version = "0.1.0";
    public const string PluginGuid = "local.backstagepass.modmanager";
    public const string DisplayName = "Backstage Pass Mod Manager";
    /// <summary>Folder name of the manager's own files in BepInEx\plugins and BepInEx\patchers.</summary>
    public const string FolderName = "BackstagePass.ModManager";
    /// <summary>The song loader's plugin GUID / config file and the setting the manager writes extra song folders into.</summary>
    public const string SongLoaderGuid = "local.backstagepass";
    public const string SongFoldersSection = "General";
    public const string SongFoldersKey = "ExtraSongFolders";
    public static SemVer SemVersion => SemVer.Parse(Version);
}

/// <summary>Where everything lives, relative to the game folder.</summary>
public sealed class ModLayout
{
    public string GameDir { get; }
    public ModLayout(string gameDir) { GameDir = Path.GetFullPath(gameDir); }

    public string ModsDir => Path.Combine(GameDir, "Mods");
    /// <summary>Extracted content of installed mods (songs ...): Mods\.content\&lt;id&gt;\&lt;type&gt;\.</summary>
    public string ContentDir => Path.Combine(ModsDir, ".content");
    /// <summary>Mods removed from the in-game menu are moved here, never deleted.</summary>
    public string RemovedDir => Path.Combine(ModsDir, ".removed");
    public string BepInExDir => Path.Combine(GameDir, "BepInEx");
    public string PluginsDir => Path.Combine(BepInExDir, "plugins");
    public string PatchersDir => Path.Combine(BepInExDir, "patchers");
    public string ConfigDir => Path.Combine(BepInExDir, "config");
    /// <summary>User choices (disabled mods). Written by the in-game menu, read by the patcher.</summary>
    public string StatePath => Path.Combine(ConfigDir, "backstagepass.modmanager.json");
    /// <summary>What the manager installed (every file), so it only ever removes its own files.</summary>
    public string InstalledPath => Path.Combine(ConfigDir, "backstagepass.modmanager.installed.json");
    /// <summary>Result of the last startup sync, shown by the in-game menu.</summary>
    public string StatusPath => Path.Combine(ConfigDir, "backstagepass.modmanager.status.json");
    public string SongLoaderConfigPath => Path.Combine(ConfigDir, ManagerInfo.SongLoaderGuid + ".cfg");
    public string ModPluginDir(string id) => Path.Combine(PluginsDir, id);
    public string ModContentDir(string id, string type) => Path.Combine(ContentDir, id, type);
}

public sealed class PendingBackup
{
    public string Id { get; set; }
    /// <summary>Full path of the .bak file in Mods\.</summary>
    public string Path { get; set; }
    public string NewVersion { get; set; }
}

/// <summary>BepInEx\config\backstagepass.modmanager.json - the user's choices.</summary>
public sealed class ManagerState
{
    public int Format { get; set; } = 1;
    public List<string> Disabled { get; set; } = new();
    /// <summary>Old mod zips replaced by an update download; deleted after the next successful sync.</summary>
    public List<PendingBackup> PendingBackups { get; set; } = new();

    public bool IsDisabled(string id) => Disabled.Any(d => string.Equals(d, id, StringComparison.OrdinalIgnoreCase));

    public void SetEnabled(string id, bool enabled)
    {
        Disabled.RemoveAll(d => string.Equals(d, id, StringComparison.OrdinalIgnoreCase));
        if (!enabled) Disabled.Add(id);
        Disabled.Sort(StringComparer.OrdinalIgnoreCase);
    }
}

public sealed class InstalledMod
{
    public string Id { get; set; }
    public string Version { get; set; }
    public string Source { get; set; }
    public string PluginFingerprint { get; set; }
    /// <summary>Paths relative to BepInEx\plugins.</summary>
    public List<string> PluginFiles { get; set; } = new();
    public string ContentFingerprint { get; set; }
    /// <summary>Paths relative to the game folder.</summary>
    public List<string> ContentFiles { get; set; } = new();
    /// <summary>"file|section|key" config defaults already considered (never re-applied).</summary>
    public List<string> AppliedConfig { get; set; } = new();
}

/// <summary>BepInEx\config\backstagepass.modmanager.installed.json - manager bookkeeping.</summary>
public sealed class InstalledRecord
{
    public int Format { get; set; } = 1;
    public string ManagerVersion { get; set; }
    public string CacheKey { get; set; }
    public Dictionary<string, InstalledMod> Mods { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Song folders the manager added to the loader's ExtraSongFolders (only these are ever removed again).</summary>
    public List<string> ManagedSongFolders { get; set; } = new();
    /// <summary>BepInEx\plugins\&lt;id&gt; folders the manager created. A folder that still holds a plugin's own files
    /// (settings, caches) after its mod was disabled stays owned, so re-enabling the mod can reuse it.</summary>
    public List<string> OwnedPluginDirs { get; set; } = new();
}

public sealed class StatusDep
{
    public string Id { get; set; }
    public string Range { get; set; }
    public string Problem { get; set; }
    public string Found { get; set; }
}

public sealed class StatusMod
{
    public string Id { get; set; }
    public string Name { get; set; }
    public string Version { get; set; }
    public string Author { get; set; }
    public string Description { get; set; }
    public string Website { get; set; }
    public string Github { get; set; }
    public string Source { get; set; }
    public string Kind { get; set; }
    /// <summary>ModStatus name: Install (= installed), Disabled, Error, MissingDependency, Duplicate, Incompatible, Cycle.</summary>
    public string Status { get; set; }
    public string Reason { get; set; }
    public List<StatusDep> MissingDeps { get; set; } = new();
    public Dictionary<string, string> Dependencies { get; set; } = new();
    public List<string> Warnings { get; set; } = new();
    public List<string> PluginFiles { get; set; } = new();
    public List<string> Content { get; set; } = new();
}

/// <summary>BepInEx\config\backstagepass.modmanager.status.json - the last sync's outcome.</summary>
public sealed class StatusReport
{
    public int Format { get; set; } = 1;
    public string ManagerVersion { get; set; }
    public DateTime GeneratedUtc { get; set; }
    /// <summary>"startup" (patcher) or "in-game" (content-only sync from the menu).</summary>
    public string Phase { get; set; }
    public List<StatusMod> Mods { get; set; } = new();
    public List<string> Messages { get; set; } = new();
}

public static class Json
{
    public static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>Loads a JSON file; returns a new T when missing. A corrupt file is reported through <paramref name="error"/> and left untouched.</summary>
    public static T Load<T>(string path, out string error) where T : new()
    {
        error = null;
        try
        {
            if (!File.Exists(path)) return new T();
            var t = JsonSerializer.Deserialize<T>(File.ReadAllText(path), Options);
            return t ?? new T();
        }
        catch (Exception e)
        {
            error = $"{Path.GetFileName(path)} could not be read ({e.Message})";
            return new T();
        }
    }

    public static void Save<T>(string path, T value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        FileUtil.WriteAllTextAtomic(path, JsonSerializer.Serialize(value, Options));
    }
}
