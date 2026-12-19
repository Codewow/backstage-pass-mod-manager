using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace BackstagePass.ModManager.Core;

/// <summary>A parsed and validated <c>backstage-mod.json</c> (see docs/mod-format.md).</summary>
public sealed class ModManifest
{
    public const string FileName = "backstage-mod.json";
    public const int CurrentFormat = 1;
    /// <summary>The manager's own id. Mods may depend on it; no mod may use it.</summary>
    public const string ManagerId = "backstagepass.modmanager";

    /// <summary>Content types this manager installs. Others are reported and ignored (room for future types).</summary>
    public static readonly string[] KnownContentTypes = { "songs", "config" };

    public int Format { get; set; } = CurrentFormat;
    public string Id { get; set; }
    public string Name { get; set; }
    public SemVer Version { get; set; }
    public string Author { get; set; } = "";
    public string Description { get; set; } = "";
    public string Website { get; set; } = "";
    /// <summary>"owner/repo" for GitHub release update checks, or null.</summary>
    public string UpdatesGithub { get; set; }
    /// <summary>mod id -> required version range.</summary>
    public Dictionary<string, VersionRange> Dependencies { get; } = new(StringComparer.OrdinalIgnoreCase);
    public List<string> Incompatible { get; } = new();
    /// <summary>Paths inside the package (files, or folders ending in '/') to install into BepInEx\plugins\&lt;id&gt;\.</summary>
    public List<string> Plugins { get; } = new();
    /// <summary>content type -> folder inside the package. Only known types are kept here; see <see cref="UnknownContent"/>.</summary>
    public Dictionary<string, string> Content { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, string> UnknownContent { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>True for a plain BepInEx plugin .dll dropped into Mods\ (synthesized manifest).</summary>
    public bool IsLoosePlugin { get; set; }

    public bool HasPlugins => Plugins.Count > 0;
    public bool HasContent => Content.Count > 0;

    static readonly Regex IdRx = new(@"^[a-z0-9](?:[a-z0-9_-]*[a-z0-9])?(?:\.[a-z0-9](?:[a-z0-9_-]*[a-z0-9])?)*$", RegexOptions.CultureInvariant);
    static readonly Regex GithubRx = new(@"^[A-Za-z0-9](?:[A-Za-z0-9-]{0,38})/[A-Za-z0-9._-]{1,100}$", RegexOptions.CultureInvariant);

    public static bool IsValidId(string id) => id != null && id.Length <= 64 && IdRx.IsMatch(id);

    public static readonly JsonDocumentOptions JsonOptions = new() { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip };

    /// <summary>Parses and validates manifest JSON. Returns null when there are errors (listed in <paramref name="errors"/>).</summary>
    public static ModManifest Parse(string json, List<string> errors, List<string> warnings)
    {
        JsonDocument doc;
        try { doc = JsonDocument.Parse(json ?? "", JsonOptions); }
        catch (JsonException e) { errors.Add($"{FileName} is not valid JSON: {e.Message}"); return null; }
        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) { errors.Add($"{FileName} must contain a JSON object"); return null; }
            var m = new ModManifest();
            int before = errors.Count;

            var known = new HashSet<string>(StringComparer.Ordinal)
            { "format", "id", "name", "version", "author", "description", "website", "updates", "dependencies", "incompatible", "plugins", "content" };
            foreach (var p in root.EnumerateObject())
                if (!known.Contains(p.Name)) warnings.Add($"unknown field '{p.Name}' ignored");

            // format
            if (root.TryGetProperty("format", out var f))
            {
                if (f.ValueKind != JsonValueKind.Number || !f.TryGetInt32(out int fv)) errors.Add("'format' must be a number");
                else if (fv < 1) errors.Add("'format' must be 1");
                else if (fv > CurrentFormat) errors.Add($"'format' {fv} needs a newer mod manager (this one reads format {CurrentFormat})");
                else m.Format = fv;
            }
            else errors.Add("missing 'format' (use 1)");

            m.Id = Str(root, "id", errors, required: true);
            if (m.Id != null)
            {
                if (!IsValidId(m.Id)) errors.Add($"'id' \"{m.Id}\" is invalid: use lowercase letters, digits, '.', '-', '_' (e.g. \"yourname.coolmod\"), at most 64 characters");
                else if (string.Equals(m.Id, ManagerId, StringComparison.OrdinalIgnoreCase)) errors.Add($"'id' \"{ManagerId}\" is reserved for the mod manager");
            }
            m.Name = Str(root, "name", errors, required: true);
            if (m.Name != null && m.Name.Trim().Length == 0) errors.Add("'name' is empty");
            var ver = Str(root, "version", errors, required: true);
            if (ver != null)
            {
                if (SemVer.TryParse(ver, out var v)) m.Version = v;
                else errors.Add($"'version' \"{ver}\" is not a semantic version (MAJOR.MINOR.PATCH, e.g. 1.0.0)");
            }
            m.Author = Str(root, "author", errors) ?? "";
            m.Description = Str(root, "description", errors) ?? "";
            m.Website = Str(root, "website", errors) ?? "";
            if (m.Website.Length > 0 && !(Uri.TryCreate(m.Website, UriKind.Absolute, out var u) && (u.Scheme == "https" || u.Scheme == "http")))
                errors.Add($"'website' \"{m.Website}\" must be an http(s) URL");

            if (root.TryGetProperty("updates", out var up))
            {
                if (up.ValueKind != JsonValueKind.Object) errors.Add("'updates' must be an object");
                else
                {
                    foreach (var p in up.EnumerateObject())
                    {
                        if (p.Name != "github") { warnings.Add($"unknown update source 'updates.{p.Name}' ignored"); continue; }
                        if (p.Value.ValueKind != JsonValueKind.String || !GithubRx.IsMatch(p.Value.GetString())) errors.Add("'updates.github' must be \"owner/repo\"");
                        else m.UpdatesGithub = p.Value.GetString();
                    }
                }
            }

            if (root.TryGetProperty("dependencies", out var deps))
            {
                if (deps.ValueKind != JsonValueKind.Object) errors.Add("'dependencies' must be an object of \"mod id\": \"version range\"");
                else
                    foreach (var p in deps.EnumerateObject())
                    {
                        if (!IsValidId(p.Name)) { errors.Add($"dependency id \"{p.Name}\" is invalid"); continue; }
                        if (m.Id != null && string.Equals(p.Name, m.Id, StringComparison.OrdinalIgnoreCase)) { errors.Add("a mod cannot depend on itself"); continue; }
                        if (p.Value.ValueKind != JsonValueKind.String) { errors.Add($"dependency \"{p.Name}\": version range must be a string (e.g. \">=1.0.0\")"); continue; }
                        if (!VersionRange.TryParse(p.Value.GetString(), out var r, out var err)) { errors.Add($"dependency \"{p.Name}\": {err}"); continue; }
                        m.Dependencies[p.Name] = r;
                    }
            }

            if (root.TryGetProperty("incompatible", out var inc))
            {
                if (inc.ValueKind != JsonValueKind.Array) errors.Add("'incompatible' must be an array of mod ids");
                else
                    foreach (var e in inc.EnumerateArray())
                    {
                        if (e.ValueKind != JsonValueKind.String || !IsValidId(e.GetString())) { errors.Add("'incompatible' entries must be mod ids"); continue; }
                        if (m.Dependencies.ContainsKey(e.GetString())) errors.Add($"\"{e.GetString()}\" is both a dependency and incompatible");
                        m.Incompatible.Add(e.GetString());
                    }
            }

            if (root.TryGetProperty("plugins", out var pl))
            {
                if (pl.ValueKind != JsonValueKind.Array) errors.Add("'plugins' must be an array of paths inside the mod");
                else
                    foreach (var e in pl.EnumerateArray())
                    {
                        var path = e.ValueKind == JsonValueKind.String ? e.GetString() : null;
                        var norm = PackagePath.Normalize(path, out var perr);
                        if (norm == null) { errors.Add($"'plugins' entry {(path == null ? "(not a string)" : "\"" + path + "\"")}: {perr}"); continue; }
                        m.Plugins.Add(path.TrimEnd().EndsWith("/") || path.TrimEnd().EndsWith("\\") ? norm + "/" : norm);
                    }
            }

            if (root.TryGetProperty("content", out var ct))
            {
                if (ct.ValueKind != JsonValueKind.Object) errors.Add("'content' must be an object of \"type\": \"folder\"");
                else
                    foreach (var p in ct.EnumerateObject())
                    {
                        var path = p.Value.ValueKind == JsonValueKind.String ? p.Value.GetString() : null;
                        var norm = PackagePath.Normalize(path, out var perr, allowRoot: true);
                        if (norm == null) { errors.Add($"'content.{p.Name}': {perr}"); continue; }
                        if (KnownContentTypes.Contains(p.Name, StringComparer.OrdinalIgnoreCase)) m.Content[p.Name.ToLowerInvariant()] = norm;
                        else { m.UnknownContent[p.Name] = norm; warnings.Add($"content type '{p.Name}' is not supported by this manager version and will be ignored"); }
                    }
            }

            if (m.Plugins.Count == 0 && m.Content.Count == 0 && errors.Count == before)
                warnings.Add("the mod has no 'plugins' and no supported 'content': it does nothing");

            return errors.Count > before ? null : m;
        }
    }

    static string Str(JsonElement root, string name, List<string> errors, bool required = false)
    {
        if (!root.TryGetProperty(name, out var e) || e.ValueKind == JsonValueKind.Null)
        {
            if (required) errors.Add($"missing '{name}'");
            return null;
        }
        if (e.ValueKind != JsonValueKind.String) { errors.Add($"'{name}' must be a string"); return null; }
        return e.GetString();
    }

    /// <summary>Synthesized manifest for a plain plugin .dll in Mods\ (id = file name without extension, no dependencies).</summary>
    public static ModManifest ForLoosePlugin(string fileName, SemVer version)
    {
        var id = System.IO.Path.GetFileNameWithoutExtension(fileName);
        var m = new ModManifest { Id = id, Name = id, Version = version ?? SemVer.Zero, IsLoosePlugin = true, Description = "Plain BepInEx plugin" };
        m.Plugins.Add(fileName);
        return m;
    }
}

/// <summary>Paths inside a mod package: forward slashes, relative, no "..", no drive letters.</summary>
public static class PackagePath
{
    /// <summary>Returns the normalized path (no leading/trailing slash) or null with an error.</summary>
    public static string Normalize(string path, out string error, bool allowRoot = false)
    {
        error = null;
        if (path == null) { error = "must be a string"; return null; }
        var p = path.Trim().Replace('\\', '/');
        if (p.StartsWith("./", StringComparison.Ordinal)) p = p.Substring(2);
        if (p.StartsWith("/", StringComparison.Ordinal) || p.Contains(':')) { error = "must be a relative path inside the mod"; return null; }
        p = p.TrimEnd('/');
        if (p.Length == 0 || p == ".") { if (allowRoot) return ""; error = "is empty"; return null; }
        foreach (var seg in p.Split('/'))
        {
            if (seg.Length == 0 || seg == "." ) { error = "contains an empty path segment"; return null; }
            if (seg == "..") { error = "must not contain '..'"; return null; }
            if (seg.IndexOfAny(System.IO.Path.GetInvalidFileNameChars()) >= 0) { error = $"contains invalid characters ('{seg}')"; return null; }
        }
        return p;
    }
}
