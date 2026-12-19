using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading;
using BackstagePass.ModManager.Core;

namespace BackstagePass.ModManager.Tests;

static class Program
{
    static int _pass, _fail;
    static readonly List<string> Failures = new();
    static string RepoRoot;
    static string TempRoot;

    static int Main(string[] args)
    {
        RepoRoot = FindRepoRoot();
        TempRoot = Path.Combine(Path.GetTempPath(), "bpmm-tests-" + Guid.NewGuid().ToString("N").Substring(0, 8));
        Directory.CreateDirectory(TempRoot);
        bool skipPs = args.Contains("--no-powershell");
        try
        {
            SemVerTests();
            RangeTests();
            ManifestTests();
            ScannerTests();
            ResolverTests();
            SyncTests();
            PatcherBinaryTests();
            if (!skipPs)
            {
                PackModTests();
                SetupTests();
            }
        }
        finally
        {
            try { Directory.Delete(TempRoot, true); } catch { }
        }
        Console.WriteLine();
        Console.WriteLine($"{_pass} passed, {_fail} failed");
        foreach (var f in Failures) Console.WriteLine("  FAIL " + f);
        return _fail == 0 ? 0 : 1;
    }

    // ------------------------------------------------------------------ mini framework

    static void Test(string name, Action body)
    {
        try { body(); _pass++; Console.WriteLine("  ok   " + name); }
        catch (Exception e) { _fail++; Failures.Add(name + ": " + e.Message); Console.WriteLine("  FAIL " + name + ": " + e.Message); }
    }

    static void True(bool c, string msg = "expected true") { if (!c) throw new Exception(msg); }
    static void False(bool c, string msg = "expected false") { if (c) throw new Exception(msg); }
    static void Eq<T>(T expected, T actual, string what = "")
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual)) throw new Exception($"{what} expected <{expected}> got <{actual}>");
    }

    static string FindRepoRoot()
    {
        var d = AppContext.BaseDirectory;
        while (d != null && !File.Exists(Path.Combine(d, "tools", "pack-mod.ps1"))) d = Path.GetDirectoryName(d);
        return d ?? throw new Exception("repo root not found");
    }

    // ------------------------------------------------------------------ helpers

    static string NewDir(string name)
    {
        var d = Path.Combine(TempRoot, name + "-" + Guid.NewGuid().ToString("N").Substring(0, 6));
        Directory.CreateDirectory(d);
        return d;
    }

    /// <summary>A fake game folder: Fake.exe + Fake_Data\ + GameAssembly.dll + BepInEx\{plugins,config}.</summary>
    static ModLayout FakeGame(string name = "game")
    {
        var d = NewDir(name);
        File.WriteAllText(Path.Combine(d, "Fake.exe"), "not really");
        Directory.CreateDirectory(Path.Combine(d, "Fake_Data"));
        File.WriteAllText(Path.Combine(d, "GameAssembly.dll"), "x");
        Directory.CreateDirectory(Path.Combine(d, "BepInEx", "plugins"));
        Directory.CreateDirectory(Path.Combine(d, "BepInEx", "config"));
        Directory.CreateDirectory(Path.Combine(d, "Mods"));
        return new ModLayout(d);
    }

    static string Manifest(string id, string version, string deps = null, string plugins = "[\"plugins/" + "X.dll\"]", string content = null, string extra = null)
    {
        var sb = new StringBuilder();
        sb.Append($"{{\"format\":1,\"id\":\"{id}\",\"name\":\"Mod {id}\",\"version\":\"{version}\",\"author\":\"t\"");
        if (deps != null) sb.Append($",\"dependencies\":{deps}");
        if (plugins != null) sb.Append($",\"plugins\":{plugins}");
        if (content != null) sb.Append($",\"content\":{content}");
        if (extra != null) sb.Append(',').Append(extra);
        sb.Append('}');
        return sb.ToString();
    }

    static string MakeZip(string dir, string fileName, string manifest, Dictionary<string, string> files = null)
    {
        var path = Path.Combine(dir, fileName);
        if (File.Exists(path)) File.Delete(path);
        using var z = ZipFile.Open(path, ZipArchiveMode.Create);
        if (manifest != null)
        {
            var e = z.CreateEntry(ModManifest.FileName);
            using var w = new StreamWriter(e.Open());
            w.Write(manifest);
        }
        foreach (var (k, v) in files ?? new())
        {
            var e = z.CreateEntry(k);
            using var w = new StreamWriter(e.Open());
            w.Write(v);
        }
        return path;
    }

    static string ModZip(ModLayout g, string id, string version, string deps = null, string dll = "X.dll", string body = null, string fileName = null) =>
        MakeZip(g.ModsDir, fileName ?? $"{id}-{version}.zip", Manifest(id, version, deps, $"[\"plugins/{dll}\"]"),
            new() { [$"plugins/{dll}"] = body ?? $"{id} {version}" });

    static ModCandidate Cand(string id, string version, string deps = null, string extra = null)
    {
        var errors = new List<string>();
        var m = ModManifest.Parse(Manifest(id, version, deps, "[]", null, extra), errors, new List<string>());
        if (m == null) throw new Exception("bad test manifest: " + string.Join("; ", errors));
        return new ModCandidate { SourcePath = $@"C:\x\{id}-{version}.zip", Manifest = m, Kind = SourceKind.Zip };
    }

    static SyncResult Sync(ModLayout g, bool plugins = true, bool content = true, bool force = false) =>
        SyncEngine.Run(g, new SyncOptions { Plugins = plugins, Content = content, Force = force, ManagerVersion = SemVer.Parse("0.1.0") }, NullLog.Instance);

    static void SetDisabled(ModLayout g, params string[] ids)
    {
        var s = Json.Load<ManagerState>(g.StatePath, out _);
        s.Disabled = ids.ToList();
        Json.Save(g.StatePath, s);
    }

    static ModDecision Dec(SyncResult r, string id) => r.Decisions.First(d => string.Equals(d.Id, id, StringComparison.OrdinalIgnoreCase));

    static void Touch(string path) => File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddSeconds(5 + Interlocked.Increment(ref _touch)));
    static int _touch;

    // ------------------------------------------------------------------ SemVer

    static void SemVerTests()
    {
        Console.WriteLine("SemVer");
        Test("parse strict", () =>
        {
            True(SemVer.TryParse("1.2.3", out var v)); Eq("1.2.3", v.ToString());
            True(SemVer.TryParse("1.0.0-beta.2+build.5", out v)); Eq("beta.2", string.Join(".", v.Pre));
            False(SemVer.TryParse("1.2", out _), "1.2 strict");
            False(SemVer.TryParse("v1.2.3", out _), "v prefix strict");
            False(SemVer.TryParse("01.2.3", out _), "leading zero");
            False(SemVer.TryParse("1.2.3-", out _), "empty pre");
            False(SemVer.TryParse("", out _));
        });
        Test("parse loose", () =>
        {
            Eq("1.2.0", SemVer.Parse("v1.2", loose: true).ToString());
            Eq("1.2.3", SemVer.Parse("1.2.3.0", loose: true).ToString());
        });
        Test("ordering", () =>
        {
            var order = new[] { "1.0.0-alpha", "1.0.0-alpha.1", "1.0.0-alpha.beta", "1.0.0-beta", "1.0.0-beta.2", "1.0.0-beta.11", "1.0.0-rc.1", "1.0.0", "1.0.1", "1.1.0", "2.0.0" }
                .Select(s => SemVer.Parse(s)).ToList();
            for (int i = 1; i < order.Count; i++) True(order[i - 1] < order[i], $"{order[i - 1]} < {order[i]}");
            Eq(0, SemVer.Parse("1.0.0+a").CompareTo(SemVer.Parse("1.0.0+b")), "build ignored");
        });
    }

    static void RangeTests()
    {
        Console.WriteLine("Version ranges");
        void Sat(string range, string v, bool expect) =>
            Eq(expect, VersionRange.Parse(range).IsSatisfiedBy(SemVer.Parse(v)), $"'{range}' vs {v}");
        Test(">= / > / < / <= / =", () =>
        {
            Sat(">=0.1.0", "0.1.0", true); Sat(">=0.1.0", "0.0.9", false);
            Sat(">1.0.0", "1.0.0", false); Sat(">1.0.0", "1.0.1", true);
            Sat("<2.0.0", "1.9.9", true); Sat("<2.0.0", "2.0.0", false);
            Sat("<=2.0.0", "2.0.0", true); Sat("=1.2.3", "1.2.3", true); Sat("1.2.3", "1.2.4", false);
            Sat(">= 1.0.0", "1.5.0", true);
        });
        Test("caret / tilde", () =>
        {
            Sat("^1.2.3", "1.9.0", true); Sat("^1.2.3", "2.0.0", false); Sat("^1.2.3", "1.2.2", false);
            Sat("^0.2.3", "0.2.9", true); Sat("^0.2.3", "0.3.0", false);
            Sat("^0.0.3", "0.0.3", true); Sat("^0.0.3", "0.0.4", false);
            Sat("~1.2.3", "1.2.9", true); Sat("~1.2.3", "1.3.0", false);
        });
        Test("partial, x, *, hyphen, AND, OR", () =>
        {
            Sat("1.x", "1.9.9", true); Sat("1.x", "2.0.0", false); Sat("1.2", "1.2.7", true); Sat("1.2", "1.3.0", false);
            Sat("*", "0.0.1", true); Sat("", "5.0.0", true);
            Sat("1.0.0 - 2.0.0", "2.0.0", true); Sat("1.0.0 - 2.0.0", "2.0.1", false); Sat("1.0.0 - 2", "2.9.0", true);
            Sat(">=1.0.0 <1.5.0", "1.4.0", true); Sat(">=1.0.0 <1.5.0", "1.5.0", false);
            Sat("^1.0.0 || ^3.0.0", "3.1.0", true); Sat("^1.0.0 || ^3.0.0", "2.1.0", false);
            Sat(">1.2", "1.2.9", false); Sat(">1.2", "1.3.0", true); Sat("<=1.2", "1.2.9", true);
        });
        Test("invalid ranges rejected", () =>
        {
            foreach (var bad in new[] { ">=", "abc", "1.2.3.4.5", ">=1.0.0 ||", "^x.y" })
                False(VersionRange.TryParse(bad, out _, out _), $"'{bad}' should be invalid");
        });
    }

    // ------------------------------------------------------------------ manifest

    static void ManifestTests()
    {
        Console.WriteLine("Manifest validation");
        ModManifest P(string json, out List<string> errors, out List<string> warnings)
        {
            errors = new(); warnings = new();
            return ModManifest.Parse(json, errors, warnings);
        }
        Test("full valid manifest (with comments and trailing comma)", () =>
        {
            var m = P(@"{
              ""format"": 1,
              ""id"": ""backstagepass.songloader"",   // comment
              ""name"": ""Backstage Pass"",
              ""version"": ""0.3.0"",
              ""author"": ""someone"",
              ""description"": ""Custom songs"",
              ""website"": ""https://github.com/owner/repo"",
              ""updates"": { ""github"": ""owner/repo"" },
              ""dependencies"": { ""backstagepass.modmanager"": "">=0.1.0"" },
              ""incompatible"": [""old.loader""],
              ""plugins"": [""plugins/BackstagePass.dll""],
              ""content"": { ""songs"": ""songs/"", ""config"": ""config"" },
            }", out var e, out var w);
            True(m != null, string.Join("; ", e));
            Eq("backstagepass.songloader", m.Id); Eq("0.3.0", m.Version.ToString()); Eq("owner/repo", m.UpdatesGithub);
            Eq(1, m.Dependencies.Count); Eq("songs", m.Content["songs"]); Eq("plugins/BackstagePass.dll", m.Plugins[0]);
            Eq(0, w.Count, "warnings");
        });
        Test("minimal content-only manifest", () =>
        {
            var m = P(@"{""format"":1,""id"":""a.songs"",""name"":""S"",""version"":""1.0.0"",""content"":{""songs"":"".""}}", out var e, out _);
            True(m != null, string.Join("; ", e));
            Eq("", m.Content["songs"]);
        });
        var bad = new (string Json, string Expect)[]
        {
            ("not json", "not valid JSON"),
            ("[]", "JSON object"),
            (@"{""id"":""a.b"",""name"":""n"",""version"":""1.0.0""}", "missing 'format'"),
            (@"{""format"":2,""id"":""a.b"",""name"":""n"",""version"":""1.0.0""}", "newer mod manager"),
            (@"{""format"":1,""name"":""n"",""version"":""1.0.0""}", "missing 'id'"),
            (@"{""format"":1,""id"":""Bad Id"",""name"":""n"",""version"":""1.0.0""}", "'id'"),
            (@"{""format"":1,""id"":""a..b"",""name"":""n"",""version"":""1.0.0""}", "'id'"),
            (@"{""format"":1,""id"":""backstagepass.modmanager"",""name"":""n"",""version"":""1.0.0""}", "reserved"),
            (@"{""format"":1,""id"":""a.b"",""version"":""1.0.0""}", "missing 'name'"),
            (@"{""format"":1,""id"":""a.b"",""name"":""n"",""version"":""1.0""}", "semantic version"),
            (@"{""format"":1,""id"":""a.b"",""name"":""n"",""version"":1}", "'version' must be a string"),
            (@"{""format"":1,""id"":""a.b"",""name"":""n"",""version"":""1.0.0"",""website"":""ftp://x""}", "website"),
            (@"{""format"":1,""id"":""a.b"",""name"":""n"",""version"":""1.0.0"",""updates"":{""github"":""nope""}}", "owner/repo"),
            (@"{""format"":1,""id"":""a.b"",""name"":""n"",""version"":""1.0.0"",""dependencies"":{""x.y"":"">>1""}}", "dependency"),
            (@"{""format"":1,""id"":""a.b"",""name"":""n"",""version"":""1.0.0"",""dependencies"":{""a.b"":""*""}}", "itself"),
            (@"{""format"":1,""id"":""a.b"",""name"":""n"",""version"":""1.0.0"",""dependencies"":[""x""]}", "'dependencies' must be an object"),
            (@"{""format"":1,""id"":""a.b"",""name"":""n"",""version"":""1.0.0"",""plugins"":[""../evil.dll""]}", ".."),
            (@"{""format"":1,""id"":""a.b"",""name"":""n"",""version"":""1.0.0"",""plugins"":[""C:/evil.dll""]}", "relative"),
            (@"{""format"":1,""id"":""a.b"",""name"":""n"",""version"":""1.0.0"",""plugins"":""x.dll""}", "array"),
            (@"{""format"":1,""id"":""a.b"",""name"":""n"",""version"":""1.0.0"",""incompatible"":[""x.y""],""dependencies"":{""x.y"":""*""}}", "both a dependency and incompatible"),
        };
        foreach (var (json, expect) in bad)
            Test($"rejects: {expect}", () =>
            {
                var m = P(json, out var e, out _);
                True(m == null, "should be invalid");
                True(e.Any(x => x.Contains(expect, StringComparison.OrdinalIgnoreCase)), $"errors [{string.Join("; ", e)}] lack '{expect}'");
            });
        Test("unknown fields and content types are warnings", () =>
        {
            var m = P(@"{""format"":1,""id"":""a.b"",""name"":""n"",""version"":""1.0.0"",""color"":""red"",""content"":{""songs"":""s"",""textures"":""t""}}", out var e, out var w);
            True(m != null, string.Join("; ", e));
            True(w.Any(x => x.Contains("color")) && w.Any(x => x.Contains("textures")), string.Join("; ", w));
            True(m.UnknownContent.ContainsKey("textures"));
        });
    }

    // ------------------------------------------------------------------ scanner

    static void ScannerTests()
    {
        Console.WriteLine("Scanner");
        var d = NewDir("scan");
        Test("zip with manifest in a single top-level folder", () =>
        {
            var p = MakeZip(d, "nested.zip", null, new()
            {
                ["MyMod/" + ModManifest.FileName] = Manifest("a.nested", "1.0.0"),
                ["MyMod/plugins/X.dll"] = "dll",
            });
            var c = ModScanner.Inspect(p);
            True(c.Valid, string.Join("; ", c.Errors));
            Eq("X.dll", c.PluginFiles.Single().Target);
        });
        Test("listed plugin file missing from zip", () =>
        {
            var p = MakeZip(d, "missing.zip", Manifest("a.missing", "1.0.0"));
            var c = ModScanner.Inspect(p);
            False(c.Valid); True(c.Errors.Any(e => e.Contains("not in the mod")), string.Join("; ", c.Errors));
        });
        Test("plugin folder entry keeps structure", () =>
        {
            var p = MakeZip(d, "folder.zip", Manifest("a.folder", "1.0.0", plugins: "[\"plugins/\"]"), new()
            {
                ["plugins/A.dll"] = "a", ["plugins/assets/x.bundle"] = "b",
            });
            var c = ModScanner.Inspect(p);
            True(c.Valid, string.Join("; ", c.Errors));
            True(c.PluginFiles.Select(x => x.Target).OrderBy(x => x).SequenceEqual(new[] { "A.dll", "assets/x.bundle" }), string.Join(",", c.PluginFiles));
        });
        Test("zip-slip entries are never exposed", () =>
        {
            var p = MakeZip(d, "slip.zip", Manifest("a.slip", "1.0.0", plugins: "[\"plugins/\"]"), new() { ["plugins/ok.dll"] = "a", ["../../evil.dll"] = "x" });
            var c = ModScanner.Inspect(p);
            True(c.Valid, string.Join("; ", c.Errors));
            Eq(1, c.PluginFiles.Count);
        });
        Test("corrupt zip reported", () =>
        {
            var p = Path.Combine(d, "corrupt.zip");
            File.WriteAllBytes(p, Encoding.ASCII.GetBytes("PK\x03\x04 this is not really a zip file at all"));
            var c = ModScanner.Inspect(p);
            False(c.Valid); True(c.Errors[0].Contains("cannot read the zip"), c.Errors[0]);
        });
        Test("songs content counts song.ini", () =>
        {
            var p = MakeZip(d, "songs.zip", Manifest("a.songs", "1.0.0", plugins: null, content: "{\"songs\":\"songs/\"}"), new()
            {
                ["songs/Song A/song.ini"] = "[song]", ["songs/Song A/notes.chart"] = "x", ["songs/Song B/song.ini"] = "[song]",
            });
            var c = ModScanner.Inspect(p);
            True(c.Valid, string.Join("; ", c.Errors)); Eq(2, c.SongCount); True(c.Summary().Contains("2 song"));
        });
        Test("ignored names", () =>
        {
            True(ModScanner.IsIgnoredName("README.txt")); True(ModScanner.IsIgnoredName(".content")); True(ModScanner.IsIgnoredName("x.zip.bak"));
            False(ModScanner.IsIgnoredName("mod.zip")); False(ModScanner.IsIgnoredName("Plugin.dll"));
        });
    }

    // ------------------------------------------------------------------ resolver

    static void ResolverTests()
    {
        Console.WriteLine("Dependency resolution");
        var mgr = SemVer.Parse("0.1.0");
        ModDecision R(List<ModDecision> ds, string id) => ds.First(d => d.Candidate.Id == id && d.Status != ModStatus.Duplicate);
        Test("all satisfied", () =>
        {
            var ds = Resolver.Resolve(new[] { Cand("a.a", "1.0.0", "{\"b.b\":\">=1.0.0\",\"backstagepass.modmanager\":\">=0.1.0\"}"), Cand("b.b", "1.2.0") }, null, mgr);
            True(ds.All(d => d.Status == ModStatus.Install), string.Join("; ", ds));
        });
        Test("missing dependency", () =>
        {
            var ds = Resolver.Resolve(new[] { Cand("a.a", "1.0.0", "{\"b.b\":\">=1.0.0\"}") }, null, mgr);
            var a = R(ds, "a.a");
            Eq(ModStatus.MissingDependency, a.Status); Eq(DepProblem.NotPresent, a.MissingDeps[0].Problem); True(a.Reason.Contains("b.b"));
        });
        Test("dependency version too low", () =>
        {
            var ds = Resolver.Resolve(new[] { Cand("a.a", "1.0.0", "{\"b.b\":\">=2.0.0\"}"), Cand("b.b", "1.5.0") }, null, mgr);
            Eq(ModStatus.MissingDependency, R(ds, "a.a").Status); Eq(DepProblem.TooOld, R(ds, "a.a").MissingDeps[0].Problem);
            Eq(ModStatus.Install, R(ds, "b.b").Status);
        });
        Test("dependency too new for a caret range", () =>
        {
            var ds = Resolver.Resolve(new[] { Cand("a.a", "1.0.0", "{\"b.b\":\"^1.0.0\"}"), Cand("b.b", "2.0.0") }, null, mgr);
            Eq(DepProblem.TooNew, R(ds, "a.a").MissingDeps[0].Problem);
        });
        Test("manager version requirement", () =>
        {
            var ds = Resolver.Resolve(new[] { Cand("a.a", "1.0.0", "{\"backstagepass.modmanager\":\">=0.5.0\"}") }, null, mgr);
            Eq(ModStatus.MissingDependency, R(ds, "a.a").Status); Eq(DepProblem.TooOld, R(ds, "a.a").MissingDeps[0].Problem);
        });
        Test("disabled dependency, and transitive failure", () =>
        {
            var ds = Resolver.Resolve(new[] { Cand("a.a", "1.0.0", "{\"b.b\":\"*\"}"), Cand("b.b", "1.0.0", "{\"c.c\":\"*\"}"), Cand("c.c", "1.0.0") }, new[] { "C.C" }, mgr);
            Eq(ModStatus.Disabled, R(ds, "c.c").Status);
            Eq(ModStatus.MissingDependency, R(ds, "b.b").Status); Eq(DepProblem.Disabled, R(ds, "b.b").MissingDeps[0].Problem);
            Eq(ModStatus.MissingDependency, R(ds, "a.a").Status); Eq(DepProblem.NotInstallable, R(ds, "a.a").MissingDeps[0].Problem);
        });
        Test("cycle", () =>
        {
            var ds = Resolver.Resolve(new[] { Cand("a.a", "1.0.0", "{\"b.b\":\"*\"}"), Cand("b.b", "1.0.0", "{\"c.c\":\"*\"}"), Cand("c.c", "1.0.0", "{\"a.a\":\"*\"}"), Cand("d.d", "1.0.0", "{\"a.a\":\"*\"}"), Cand("e.e", "1.0.0") }, null, mgr);
            foreach (var id in new[] { "a.a", "b.b", "c.c" }) Eq(ModStatus.Cycle, R(ds, id).Status, id);
            True(R(ds, "a.a").Reason.Contains("->"));
            Eq(ModStatus.MissingDependency, R(ds, "d.d").Status);
            Eq(ModStatus.Install, R(ds, "e.e").Status);
        });
        Test("duplicates: highest version wins", () =>
        {
            var ds = Resolver.Resolve(new[] { Cand("a.a", "1.0.0"), Cand("a.a", "1.10.0"), Cand("a.a", "1.9.0") }, null, mgr);
            Eq(1, ds.Count(d => d.Status == ModStatus.Install));
            Eq("1.10.0", ds.Single(d => d.Status == ModStatus.Install).Candidate.Manifest.Version.ToString());
            Eq(2, ds.Count(d => d.Status == ModStatus.Duplicate));
        });
        Test("incompatible", () =>
        {
            var ds = Resolver.Resolve(new[] { Cand("a.a", "1.0.0", extra: "\"incompatible\":[\"b.b\"]"), Cand("b.b", "1.0.0") }, null, mgr);
            Eq(ModStatus.Incompatible, R(ds, "a.a").Status); Eq(ModStatus.Install, R(ds, "b.b").Status);
            var ds2 = Resolver.Resolve(new[] { Cand("a.a", "1.0.0", extra: "\"incompatible\":[\"b.b\"]"), Cand("b.b", "1.0.0") }, new[] { "b.b" }, mgr);
            Eq(ModStatus.Install, R(ds2, "a.a").Status);
        });
        Test("dependents", () =>
        {
            var ds = Resolver.Resolve(new[] { Cand("a.a", "1.0.0", "{\"b.b\":\"*\"}"), Cand("b.b", "1.0.0", "{\"c.c\":\"*\"}"), Cand("c.c", "1.0.0"), Cand("z.z", "1.0.0") }, null, mgr);
            True(Resolver.Dependents(ds, "c.c").OrderBy(x => x).SequenceEqual(new[] { "a.a", "b.b" }));
        });
    }

    // ------------------------------------------------------------------ sync

    static void SyncTests()
    {
        Console.WriteLine("Sync against a fake game folder");
        Test("install, unchanged, update, disable, enable, remove", () =>
        {
            var g = FakeGame();
            var z = ModZip(g, "test.alpha", "1.0.0", dll: "Alpha.dll");
            var r = Sync(g);
            False(r.Unchanged); Eq(ModStatus.Install, Dec(r, "test.alpha").Status);
            var dll = Path.Combine(g.PluginsDir, "test.alpha", "Alpha.dll");
            True(File.Exists(dll)); Eq("test.alpha 1.0.0", File.ReadAllText(dll));
            True(File.Exists(Path.Combine(g.ModsDir, "README.txt")), "README written");
            True(File.Exists(g.StatusPath) && File.Exists(g.InstalledPath));

            r = Sync(g);
            True(r.Unchanged, "second run should be a no-op"); Eq(0, r.FilesWritten);

            // a plugin writes its own file next to its dll: must survive updates and removal
            File.WriteAllText(Path.Combine(g.PluginsDir, "test.alpha", "user-data.json"), "keep me");

            File.Delete(z);
            ModZip(g, "test.alpha", "1.1.0", dll: "Alpha.dll");
            r = Sync(g);
            False(r.Unchanged); Eq(PluginChange.Update, r.PluginChanges["test.alpha"]);
            Eq("test.alpha 1.1.0", File.ReadAllText(dll));

            SetDisabled(g, "test.alpha");
            r = Sync(g);
            Eq(ModStatus.Disabled, Dec(r, "test.alpha").Status);
            False(File.Exists(dll), "disabled mod's dll removed");
            True(File.Exists(Path.Combine(g.PluginsDir, "test.alpha", "user-data.json")), "plugin's own file kept");

            SetDisabled(g);
            r = Sync(g);
            True(File.Exists(dll), "re-enabled");

            foreach (var f in Directory.GetFiles(g.ModsDir, "*.zip")) File.Delete(f);
            r = Sync(g);
            False(File.Exists(dll), "removed mod uninstalled");
            True(File.Exists(Path.Combine(g.PluginsDir, "test.alpha", "user-data.json")), "plugin's own file kept after removal");
            var rec = Json.Load<InstalledRecord>(g.InstalledPath, out _);
            Eq(0, rec.Mods.Count, "record empty");
        });
        Test("files changed outside (deleted dll) trigger a re-install", () =>
        {
            var g = FakeGame();
            ModZip(g, "test.beta", "1.0.0", dll: "Beta.dll");
            Sync(g);
            var dll = Path.Combine(g.PluginsDir, "test.beta", "Beta.dll");
            File.Delete(dll);
            var r = Sync(g);
            False(r.Unchanged); True(File.Exists(dll));
        });
        Test("loose plugin dll", () =>
        {
            var g = FakeGame();
            File.WriteAllText(Path.Combine(g.ModsDir, "CoolPlugin.dll"), "dll bytes");
            var r = Sync(g);
            Eq(ModStatus.Install, Dec(r, "CoolPlugin").Status);
            True(File.Exists(Path.Combine(g.PluginsDir, "CoolPlugin", "CoolPlugin.dll")));
            File.Delete(Path.Combine(g.ModsDir, "CoolPlugin.dll"));
            Sync(g);
            False(Directory.Exists(Path.Combine(g.PluginsDir, "CoolPlugin")), "empty folder pruned");
        });
        Test("corrupt zip ignored with error; others still install", () =>
        {
            var g = FakeGame();
            File.WriteAllText(Path.Combine(g.ModsDir, "broken.zip"), "garbage");
            ModZip(g, "test.ok", "1.0.0");
            var r = Sync(g);
            Eq(ModStatus.Error, Dec(r, "broken.zip").Status);
            Eq(ModStatus.Install, Dec(r, "test.ok").Status);
            var report = Json.Load<StatusReport>(g.StatusPath, out _);
            True(report.Mods.Any(m => m.Source == "broken.zip" && m.Status == "Error" && m.Reason.Contains("zip")));
        });
        Test("folder mod and folder without manifest", () =>
        {
            var g = FakeGame();
            var md = Path.Combine(g.ModsDir, "MyFolderMod");
            Directory.CreateDirectory(Path.Combine(md, "plugins"));
            File.WriteAllText(Path.Combine(md, ModManifest.FileName), Manifest("test.folder", "1.0.0", plugins: "[\"plugins/F.dll\"]"));
            File.WriteAllText(Path.Combine(md, "plugins", "F.dll"), "f");
            Directory.CreateDirectory(Path.Combine(g.ModsDir, "random-folder"));
            var r = Sync(g);
            Eq(ModStatus.Install, Dec(r, "test.folder").Status);
            Eq(ModStatus.Error, Dec(r, "random-folder").Status);
            True(File.Exists(Path.Combine(g.PluginsDir, "test.folder", "F.dll")));
        });
        Test("never overwrites a plugin folder it did not create", () =>
        {
            var g = FakeGame();
            var foreign = Path.Combine(g.PluginsDir, "test.gamma");
            Directory.CreateDirectory(foreign);
            File.WriteAllText(Path.Combine(foreign, "Gamma.dll"), "user's own copy");
            ModZip(g, "test.gamma", "1.0.0", dll: "Gamma.dll");
            var r = Sync(g);
            Eq(ModStatus.Error, Dec(r, "test.gamma").Status);
            Eq("user's own copy", File.ReadAllText(Path.Combine(foreign, "Gamma.dll")));
            foreach (var f in Directory.GetFiles(g.ModsDir, "*.zip")) File.Delete(f);
            Sync(g);
            True(File.Exists(Path.Combine(foreign, "Gamma.dll")), "foreign file survives removal of the mod");
        });
        Test("missing dependency: not installed; installed once the dependency arrives", () =>
        {
            var g = FakeGame();
            ModZip(g, "test.child", "1.0.0", deps: "{\"test.parent\":\">=1.0.0\"}", dll: "Child.dll");
            var r = Sync(g);
            Eq(ModStatus.MissingDependency, Dec(r, "test.child").Status);
            False(File.Exists(Path.Combine(g.PluginsDir, "test.child", "Child.dll")));
            ModZip(g, "test.parent", "1.0.0", dll: "Parent.dll");
            r = Sync(g);
            Eq(ModStatus.Install, Dec(r, "test.child").Status);
            True(File.Exists(Path.Combine(g.PluginsDir, "test.child", "Child.dll")));
        });
        Test("duplicate ids: highest version installed", () =>
        {
            var g = FakeGame();
            ModZip(g, "test.dup", "1.0.0", dll: "Dup.dll", fileName: "dup-old.zip");
            ModZip(g, "test.dup", "2.0.0", dll: "Dup.dll", fileName: "dup-new.zip");
            var r = Sync(g);
            Eq(1, r.Decisions.Count(d => d.Status == ModStatus.Duplicate));
            Eq("test.dup 2.0.0", File.ReadAllText(Path.Combine(g.PluginsDir, "test.dup", "Dup.dll")));
        });
        Test("songs content + ExtraSongFolders keeps the user's own folders", () =>
        {
            var g = FakeGame();
            File.WriteAllText(g.SongLoaderConfigPath, "[General]\r\n\r\n## Extra folders\r\n# Setting type: String\r\n# Default value: \r\nExtraSongFolders = D:\\MySongs\r\n\r\nEnabled = true\r\n");
            MakeZip(g.ModsDir, "pack.zip", Manifest("test.songpack", "1.0.0", plugins: null, content: "{\"songs\":\"songs\"}"), new()
            {
                ["songs/A/song.ini"] = "[song]\nname=A", ["songs/A/notes.chart"] = "c",
            });
            var r = Sync(g);
            var songDir = g.ModContentDir("test.songpack", "songs");
            True(File.Exists(Path.Combine(songDir, "A", "song.ini")));
            var cfg = CfgText.Load(g.SongLoaderConfigPath);
            cfg.TryGet("General", "ExtraSongFolders", out var v);
            Eq("D:\\MySongs;" + songDir, v);
            True(cfg.TryGet("General", "Enabled", out _), "other keys kept");

            SetDisabled(g, "test.songpack");
            Sync(g);
            False(Directory.Exists(songDir), "disabled pack content removed");
            CfgText.Load(g.SongLoaderConfigPath).TryGet("General", "ExtraSongFolders", out v);
            Eq("D:\\MySongs", v);
        });
        Test("ExtraSongFolders created when the loader config does not exist yet", () =>
        {
            var g = FakeGame();
            MakeZip(g.ModsDir, "pack.zip", Manifest("test.pack2", "1.0.0", plugins: null, content: "{\"songs\":\"\"}"), new() { ["S/song.ini"] = "x" });
            Sync(g);
            True(CfgText.Load(g.SongLoaderConfigPath).TryGet("General", "ExtraSongFolders", out var v));
            Eq(g.ModContentDir("test.pack2", "songs"), v);
            False(File.Exists(Path.Combine(g.ModContentDir("test.pack2", "songs"), ModManifest.FileName)), "manifest not copied as content");
        });
        Test("unchanged check notices a lost ExtraSongFolders value", () =>
        {
            var g = FakeGame();
            MakeZip(g.ModsDir, "pack.zip", Manifest("test.pack3", "1.0.0", plugins: null, content: "{\"songs\":\"songs\"}"), new() { ["songs/S/song.ini"] = "x" });
            Sync(g);
            File.WriteAllText(g.SongLoaderConfigPath, "[General]\r\nExtraSongFolders = \r\n");
            var r = Sync(g);
            False(r.Unchanged);
            CfgText.Load(g.SongLoaderConfigPath).TryGet("General", "ExtraSongFolders", out var v);
            Eq(g.ModContentDir("test.pack3", "songs"), v);
        });
        Test("config defaults only for keys the user has not set", () =>
        {
            var g = FakeGame();
            var target = Path.Combine(g.ConfigDir, "some.plugin.cfg");
            File.WriteAllText(target, "[General]\r\n\r\n# Setting type: Boolean\r\n# Default value: false\r\nFancy = false\r\n\r\n# Default value: 1\r\nSpeed = 3\r\n");
            MakeZip(g.ModsDir, "cfg.zip", Manifest("test.cfg", "1.0.0", plugins: null, content: "{\"config\":\"config\"}"), new()
            {
                ["config/some.plugin.cfg"] = "[General]\nFancy = true\nSpeed = 2\nNewKey = hello\n[Other]\nX = 1\n",
            });
            Sync(g);
            var c = CfgText.Load(target);
            c.TryGet("General", "Fancy", out var fancy); c.TryGet("General", "Speed", out var speed); c.TryGet("General", "NewKey", out var nk); c.TryGet("Other", "X", out var x);
            Eq("true", fancy, "default value replaced"); Eq("3", speed, "user value kept"); Eq("hello", nk); Eq("1", x);
            // user flips Fancy back to the default: the manager must not re-apply it
            c.Set("General", "Fancy", "false"); c.Save(target);
            Sync(g, force: true);
            CfgText.Load(target).TryGet("General", "Fancy", out fancy);
            Eq("false", fancy, "applied once only");
        });
        Test("in-game (content only) sync leaves plugins alone and reports pending restarts", () =>
        {
            var g = FakeGame();
            ModZip(g, "test.code", "1.0.0", dll: "Code.dll");
            var r = Sync(g, plugins: false);
            Eq(PluginChange.Install, r.PluginChanges["test.code"]);
            False(File.Exists(Path.Combine(g.PluginsDir, "test.code", "Code.dll")), "no plugin files while the game runs");
            r = Sync(g);
            True(File.Exists(Path.Combine(g.PluginsDir, "test.code", "Code.dll")));
            r = Sync(g);
            True(r.Unchanged);
        });
        Test("update backup (.bak) removed after a successful sync only", () =>
        {
            var g = FakeGame();
            var newZip = ModZip(g, "test.upd", "2.0.0", dll: "U.dll");
            var bak = Path.Combine(g.ModsDir, "test.upd-1.0.0.zip.bak");
            File.WriteAllText(bak, "old zip");
            var other = Path.Combine(g.ModsDir, "unrelated.zip.bak");
            File.WriteAllText(other, "someone else's");
            var st = new ManagerState(); st.PendingBackups.Add(new PendingBackup { Id = "test.upd", Path = bak, NewVersion = "2.0.0" });
            Json.Save(g.StatePath, st);
            // first: the new zip is broken -> backup kept
            File.WriteAllText(newZip, "broken");
            Sync(g);
            True(File.Exists(bak), "kept while the update does not install");
            ModZip(g, "test.upd", "2.0.0", dll: "U.dll");
            Sync(g);
            False(File.Exists(bak), "removed after success");
            True(File.Exists(other), "unrelated .bak untouched");
            Eq(0, Json.Load<ManagerState>(g.StatePath, out _).PendingBackups.Count);
        });
        Test("corrupt state file: everything enabled, file left as is", () =>
        {
            var g = FakeGame();
            File.WriteAllText(g.StatePath, "{ not json");
            ModZip(g, "test.st", "1.0.0");
            var r = Sync(g);
            Eq(ModStatus.Install, Dec(r, "test.st").Status);
            Eq("{ not json", File.ReadAllText(g.StatePath));
            True(r.Report.Messages.Any(m => m.Contains("could not be read")));
        });
        Test("sync is fast when nothing changed (50 mods)", () =>
        {
            var g = FakeGame();
            for (int i = 0; i < 50; i++) ModZip(g, $"test.many{i}", "1.0.0", dll: $"M{i}.dll");
            Sync(g);
            var sw = Stopwatch.StartNew();
            var r = Sync(g);
            sw.Stop();
            True(r.Unchanged);
            True(sw.ElapsedMilliseconds < 500, $"took {sw.ElapsedMilliseconds} ms");
            Console.WriteLine($"         (unchanged check for 50 mods: {sw.ElapsedMilliseconds} ms)");
        });
        Test("missing Mods folder is created", () =>
        {
            var g = FakeGame();
            Directory.Delete(g.ModsDir, true);
            var r = Sync(g);
            True(Directory.Exists(g.ModsDir));
        });
    }

    // ------------------------------------------------------------------ the built patcher against the real BepInEx core

    /// <summary>GameDir from local.props (only read: the real BepInEx\core is loaded from there, nothing is written).</summary>
    static string ReadGameDir()
    {
        var p = Path.Combine(RepoRoot, "local.props");
        if (!File.Exists(p)) return null;
        var m = System.Text.RegularExpressions.Regex.Match(File.ReadAllText(p), "<GameDir>(.*?)</GameDir>");
        return m.Success ? m.Groups[1].Value.Trim() : null;
    }

    static void PatcherBinaryTests()
    {
        Console.WriteLine("Built patcher vs. the real BepInEx be.794 core (read-only)");
        var gameDir = ReadGameDir();
        var core = gameDir == null ? null : Path.Combine(gameDir, "BepInEx", "core");
        var dll = Path.Combine(RepoRoot, "src", "Patcher", "bin", "Release", "net6.0", "BackstagePass.ModManager.Patcher.dll");
        if (core == null || !File.Exists(Path.Combine(core, "BepInEx.Preloader.Core.dll")) || !File.Exists(dll))
        {
            Console.WriteLine("  skip (needs local.props GameDir with BepInEx, and a Release build of src/Patcher)");
            return;
        }
        var alc = new System.Runtime.Loader.AssemblyLoadContext("bpmm-patcher-test", isCollectible: false);
        alc.Resolving += (ctx, name) =>
        {
            var p = Path.Combine(core, name.Name + ".dll");
            return File.Exists(p) ? ctx.LoadFromAssemblyPath(p) : null;
        };
        System.Reflection.Assembly asm = null;
        Type t = null;
        Test("patcher type is a BasePatcher with [PatcherPluginInfo]", () =>
        {
            asm = alc.LoadFromAssemblyPath(dll);
            t = asm.GetType("BackstagePass.ModManager.Patcher.ModSyncPatcher", true);
            Eq("BepInEx.Preloader.Core.Patching.BasePatcher", t.BaseType.FullName);
            var attr = t.GetCustomAttributesData().SingleOrDefault(a => a.AttributeType.FullName == "BepInEx.Preloader.Core.Patching.PatcherPluginInfoAttribute");
            True(attr != null, "attribute missing");
            Eq(3, attr.ConstructorArguments.Count);
            var init = t.GetMethod("Initialize");
            Eq(t.BaseType, init.GetBaseDefinition().DeclaringType, "Initialize overrides BasePatcher.Initialize");
            True(init.GetBaseDefinition().IsVirtual);
        });
        Test("patcher Initialize syncs a fake game", () =>
        {
            if (t == null) throw new Exception("type not loaded");
            var g = FakeGame("patchergame");
            ModZip(g, "test.realpatcher", "1.0.0", dll: "RealPatcher.dll");
            var bepCore = alc.LoadFromAssemblyName(new System.Reflection.AssemblyName("BepInEx.Core"));
            var paths = bepCore.GetType("BepInEx.Paths", true);
            var set = paths.GetMethods(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)
                           .First(m => m.Name == "SetExecutablePath");
            var ps = set.GetParameters();
            var args = new object[ps.Length];
            for (int i = 0; i < ps.Length; i++)
                args[i] = i == 0 ? Path.Combine(g.GameDir, "Fake.exe") : i == 1 && ps[i].ParameterType == typeof(string) ? g.BepInExDir : ps[i].HasDefaultValue ? ps[i].DefaultValue : null;
            set.Invoke(null, args);
            Eq(FileUtil.Norm(g.GameDir), FileUtil.Norm((string)paths.GetProperty("GameRootPath").GetValue(null)), "Paths.GameRootPath");
            var patcher = Activator.CreateInstance(t);
            t.GetMethod("Initialize").Invoke(patcher, null);
            True(File.Exists(Path.Combine(g.PluginsDir, "test.realpatcher", "RealPatcher.dll")), "plugin installed by the real patcher binary");
            True(File.Exists(g.StatusPath));
        });
    }

    // ------------------------------------------------------------------ PowerShell tools

    static (int Code, string Out) Ps(string script, params string[] args)
    {
        var psi = new ProcessStartInfo("powershell.exe")
        {
            RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true,
        };
        foreach (var a in new[] { "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", script }.Concat(args)) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi);
        var so = p.StandardOutput.ReadToEndAsync(); var se = p.StandardError.ReadToEndAsync();
        p.WaitForExit(180000);
        return (p.ExitCode, so.Result + se.Result);
    }

    static void PackModTests()
    {
        Console.WriteLine("pack-mod.ps1");
        var script = Path.Combine(RepoRoot, "tools", "pack-mod.ps1");
        Test("round trip: packed zip validates and installs", () =>
        {
            var src = NewDir("packsrc");
            var manifest = Path.Combine(src, ModManifest.FileName);
            File.WriteAllText(manifest, @"{
  // comments are allowed
  ""format"": 1, ""id"": ""test.packed"", ""name"": ""Packed"", ""version"": ""1.2.3"",
  ""dependencies"": { ""backstagepass.modmanager"": "">=0.1.0"" },
  ""plugins"": [""plugins/Packed.dll"", ""plugins/Helper.dll""],
  ""content"": { ""songs"": ""songs/"" }
}");
            var dll = Path.Combine(src, "Packed.dll"); File.WriteAllText(dll, "packed dll");
            var dll2 = Path.Combine(src, "Helper.dll"); File.WriteAllText(dll2, "helper");
            var songs = Path.Combine(src, "songsrc", "Song One"); Directory.CreateDirectory(songs);
            File.WriteAllText(Path.Combine(songs, "song.ini"), "[song]"); File.WriteAllText(Path.Combine(songs, "notes.chart"), "c");
            var outDir = NewDir("packout");
            var (code, output) = Ps(script, "-Manifest", manifest, "-Plugin", dll + "," + dll2, "-Content", Path.Combine(src, "songsrc"), "-Out", outDir);
            Eq(0, code, "exit code: " + output);
            var zip = Path.Combine(outDir, "test.packed-1.2.3.zip");
            True(File.Exists(zip), "zip produced: " + output);
            using (var z = ZipFile.OpenRead(zip))
                True(z.Entries.All(e => !e.FullName.Contains('\\')), "forward slashes only");
            var c = ModScanner.Inspect(zip);
            True(c.Valid, string.Join("; ", c.Errors));
            Eq(2, c.PluginFiles.Count); Eq(1, c.SongCount);
            var g = FakeGame();
            File.Copy(zip, Path.Combine(g.ModsDir, Path.GetFileName(zip)));
            var r = Sync(g);
            Eq(ModStatus.Install, Dec(r, "test.packed").Status);
            Eq("packed dll", File.ReadAllText(Path.Combine(g.PluginsDir, "test.packed", "Packed.dll")));
        });
        Test("rejects an invalid manifest", () =>
        {
            var src = NewDir("packbad");
            var manifest = Path.Combine(src, ModManifest.FileName);
            File.WriteAllText(manifest, @"{ ""format"": 1, ""id"": ""Bad Id"", ""name"": ""x"", ""version"": ""1.0"" }");
            var (code, output) = Ps(script, "-Manifest", manifest, "-Out", NewDir("packbadout"));
            True(code != 0, "should fail");
            True(output.Contains("id") && output.Contains("version"), output);
        });
        Test("rejects a plugin listed in the manifest but not passed", () =>
        {
            var src = NewDir("packmiss");
            var manifest = Path.Combine(src, ModManifest.FileName);
            File.WriteAllText(manifest, Manifest("test.miss", "1.0.0", plugins: "[\"plugins/Missing.dll\"]"));
            var (code, output) = Ps(script, "-Manifest", manifest, "-Out", NewDir("packmissout"));
            True(code != 0, "should fail: " + output);
            True(output.Contains("Missing.dll"), output);
        });
    }

    static void SetupTests()
    {
        Console.WriteLine("Setup (pack-setup.ps1 + Install.bat payload) into a fake game");
        Test("pack-setup then install into a fake game, then uninstall", () =>
        {
            // payload: prebuilt patcher (any file works for the installer) + a mod zip
            var bin = NewDir("setupbin");
            var patcher = Path.Combine(bin, "BackstagePass.ModManager.Patcher.dll"); File.WriteAllText(patcher, "patcher");
            var plugin = Path.Combine(bin, "BackstagePass.ModManager.dll"); File.WriteAllText(plugin, "menu");
            var modZip = MakeZip(bin, "test.setupmod-1.0.0.zip", Manifest("test.setupmod", "1.0.0", plugins: "[\"plugins/SetupMod.dll\"]"), new() { ["plugins/SetupMod.dll"] = "m" });
            var outDir = NewDir("setupout");
            var (code, output) = Ps(Path.Combine(RepoRoot, "tools", "pack-setup.ps1"), "-Version", "9.9.9", "-Mods", modZip, "-PatcherDll", patcher, "-PluginDll", plugin, "-Out", outDir);
            Eq(0, code, "pack-setup: " + output);
            var setupZip = Path.Combine(outDir, "BackstagePass-Setup-9.9.9.zip");
            True(File.Exists(setupZip), output);
            using (var sz = ZipFile.OpenRead(setupZip))
                True(sz.Entries.All(en => !en.FullName.Contains('\\')), "setup zip uses forward slashes");
            var unpacked = NewDir("setupunzip");
            ZipFile.ExtractToDirectory(setupZip, unpacked);
            var root = Directory.GetDirectories(unpacked).Single();
            True(File.Exists(Path.Combine(root, "Install.bat")) && File.Exists(Path.Combine(root, "Uninstall.bat")));
            True(File.Exists(Path.Combine(root, "mods", "test.setupmod-1.0.0.zip")), "mod zip in setup");

            // fake game with BepInEx "installed" so nothing is downloaded
            var g = FakeGame("setupgame");
            Directory.CreateDirectory(Path.Combine(g.BepInExDir, "core"));
            File.WriteAllText(Path.Combine(g.BepInExDir, "core", "BepInEx.Unity.IL2CPP.dll"), "x");
            File.WriteAllText(Path.Combine(g.GameDir, "winhttp.dll"), "x");
            // an older copy of the same mod already in Mods\ (different file name) is moved aside, not deleted
            ModZip(g, "test.setupmod", "0.9.0", dll: "SetupMod.dll", fileName: "old-setupmod.zip");
            // a legacy manual install of the same plugin dll is moved to a backup folder
            Directory.CreateDirectory(Path.Combine(g.PluginsDir, "SetupModLegacy"));
            File.WriteAllText(Path.Combine(g.PluginsDir, "SetupModLegacy", "SetupMod.dll"), "legacy");
            // an unrelated plugin stays
            Directory.CreateDirectory(Path.Combine(g.PluginsDir, "Other"));
            File.WriteAllText(Path.Combine(g.PluginsDir, "Other", "Other.dll"), "other");

            (code, output) = Ps(Path.Combine(root, "files", "install.ps1"), "-GameDir", g.GameDir, "-Quiet");
            Eq(0, code, "install: " + output);
            True(File.Exists(Path.Combine(g.PatchersDir, "BackstagePass.ModManager", "BackstagePass.ModManager.Patcher.dll")), "patcher installed");
            True(File.Exists(Path.Combine(g.PluginsDir, "BackstagePass.ModManager", "BackstagePass.ModManager.dll")), "menu installed");
            True(File.Exists(Path.Combine(g.ModsDir, "test.setupmod-1.0.0.zip")), "mod copied");
            True(File.Exists(Path.Combine(g.ModsDir, "README.txt")), "README");
            False(File.Exists(Path.Combine(g.ModsDir, "old-setupmod.zip")), "old copy moved");
            True(File.Exists(Path.Combine(g.RemovedDir, "old-setupmod.zip")), "old copy kept in .removed");
            False(Directory.Exists(Path.Combine(g.PluginsDir, "SetupModLegacy")), "legacy folder moved");
            True(Directory.GetFiles(Path.Combine(g.BepInExDir, "backstagepass-legacy"), "SetupMod.dll", SearchOption.AllDirectories).Length == 1, "legacy kept as backup");
            True(File.Exists(Path.Combine(g.PluginsDir, "Other", "Other.dll")), "unrelated plugin untouched");

            // then the patcher would sync at game start
            var r = Sync(g);
            Eq(ModStatus.Install, Dec(r, "test.setupmod").Status);
            True(File.Exists(Path.Combine(g.PluginsDir, "test.setupmod", "SetupMod.dll")));

            // running the installer again is harmless
            (code, output) = Ps(Path.Combine(root, "files", "install.ps1"), "-GameDir", g.GameDir, "-Quiet");
            Eq(0, code, "re-install: " + output);

            (code, output) = Ps(Path.Combine(root, "files", "uninstall.ps1"), "-GameDir", g.GameDir, "-Quiet");
            Eq(0, code, "uninstall: " + output);
            False(Directory.Exists(Path.Combine(g.PatchersDir, "BackstagePass.ModManager")), "patcher removed");
            False(Directory.Exists(Path.Combine(g.PluginsDir, "BackstagePass.ModManager")), "menu removed");
            False(File.Exists(Path.Combine(g.PluginsDir, "test.setupmod", "SetupMod.dll")), "managed mod files removed");
            True(File.Exists(Path.Combine(g.ModsDir, "test.setupmod-1.0.0.zip")), "the user's mod zips are kept");
            True(File.Exists(Path.Combine(g.PluginsDir, "Other", "Other.dll")), "unrelated plugin untouched");
            True(File.Exists(Path.Combine(g.BepInExDir, "core", "BepInEx.Unity.IL2CPP.dll")), "BepInEx kept (other plugins exist)");
        });
    }
}
