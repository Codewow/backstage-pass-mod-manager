using System;
using System.Collections.Generic;
using System.Linq;

namespace BackstagePass.ModManager.Core;

public enum ModStatus
{
    /// <summary>Valid, enabled, dependencies met: installed.</summary>
    Install,
    Disabled,
    /// <summary>Broken manifest / package (see reason).</summary>
    Error,
    MissingDependency,
    /// <summary>Another copy of the same id with a higher version is used instead.</summary>
    Duplicate,
    Incompatible,
    /// <summary>Part of a dependency cycle.</summary>
    Cycle,
}

public enum DepProblem { NotPresent, Disabled, TooOld, TooNew, NotInstallable }

public sealed class MissingDep
{
    public string Id { get; set; }
    public string Range { get; set; }
    public DepProblem Problem { get; set; }
    /// <summary>Version found (if any).</summary>
    public string Found { get; set; }

    public override string ToString() => Problem switch
    {
        DepProblem.NotPresent => $"{Id} {Range} (not installed)",
        DepProblem.Disabled => $"{Id} {Range} (disabled)",
        DepProblem.TooOld => $"{Id} {Range} (found {Found}, too old)",
        DepProblem.TooNew => $"{Id} {Range} (found {Found}, not compatible)",
        _ => $"{Id} {Range} (present but not installable)",
    };
}

public sealed class ModDecision
{
    public ModCandidate Candidate { get; set; }
    public ModStatus Status { get; set; }
    public string Reason { get; set; } = "";
    public List<MissingDep> MissingDeps { get; } = new();
    public string Id => Candidate.DisplayId;
    public override string ToString() => $"{Id}: {Status}{(Reason.Length > 0 ? " - " + Reason : "")}";
}

/// <summary>Decides which mods get installed: validation, duplicates, enabled state, incompatibilities, cycles, dependency ranges.</summary>
public static class Resolver
{
    public static List<ModDecision> Resolve(IEnumerable<ModCandidate> candidates, ICollection<string> disabled, SemVer managerVersion)
    {
        var cmp = StringComparer.OrdinalIgnoreCase;
        var disabledSet = new HashSet<string>(disabled ?? Array.Empty<string>(), cmp);
        var decisions = candidates.Select(c => new ModDecision { Candidate = c, Status = ModStatus.Install }).ToList();

        // 1. invalid
        foreach (var d in decisions.Where(d => !d.Candidate.Valid))
        {
            d.Status = ModStatus.Error;
            d.Reason = d.Candidate.Errors.FirstOrDefault() ?? "invalid mod";
        }

        // 2. duplicates: the highest version wins (ties: the most recently modified source)
        foreach (var g in decisions.Where(d => d.Status == ModStatus.Install).GroupBy(d => d.Candidate.Id, cmp))
        {
            var ordered = g.OrderByDescending(d => d.Candidate.Manifest.Version)
                           .ThenByDescending(d => d.Candidate.LastWriteUtc)
                           .ThenBy(d => d.Candidate.SourceName, cmp).ToList();
            var win = ordered[0];
            foreach (var lose in ordered.Skip(1))
            {
                lose.Status = ModStatus.Duplicate;
                lose.Reason = $"another copy of {lose.Candidate.Id} is used instead: {win.Candidate.SourceName} (v{win.Candidate.Manifest.Version}); remove {lose.Candidate.SourceName}";
            }
        }

        // 3. disabled
        foreach (var d in decisions.Where(d => d.Status == ModStatus.Install && disabledSet.Contains(d.Candidate.Id)))
        {
            d.Status = ModStatus.Disabled;
            d.Reason = "disabled in the mod manager";
        }

        var active = decisions.Where(d => d.Status == ModStatus.Install).ToDictionary(d => d.Candidate.Id, cmp);

        // 4. incompatibilities: the mod that declares the conflict is held back
        foreach (var d in active.Values.ToList())
        {
            var clash = d.Candidate.Manifest.Incompatible.Where(i => active.ContainsKey(i) && active[i] != d).ToList();
            if (clash.Count == 0) continue;
            d.Status = ModStatus.Incompatible;
            d.Reason = "incompatible with " + string.Join(", ", clash.Select(i => active[i].Candidate.Manifest.Name + " (" + i + ")")) + "; disable one of them";
        }
        foreach (var k in active.Where(kv => kv.Value.Status != ModStatus.Install).Select(kv => kv.Key).ToList()) active.Remove(k);

        // 5. cycles among active mods
        foreach (var cyc in FindCycles(active))
            foreach (var id in cyc)
            {
                var d = active[id];
                if (d.Status != ModStatus.Install) continue;
                d.Status = ModStatus.Cycle;
                d.Reason = "dependency cycle: " + string.Join(" -> ", cyc.Append(cyc[0]));
            }
        foreach (var k in active.Where(kv => kv.Value.Status != ModStatus.Install).Select(kv => kv.Key).ToList()) active.Remove(k);

        // 6. dependencies, to a fixpoint (a mod held back makes its dependents fail too)
        var byId = decisions.Where(d => d.Candidate.Valid).GroupBy(d => d.Candidate.Id, cmp)
                            .ToDictionary(g => g.Key, g => g.OrderBy(d => d.Status == ModStatus.Install ? 0 : d.Status == ModStatus.Disabled ? 1 : 2)
                                                         .ThenByDescending(d => d.Candidate.Manifest.Version).First(), cmp);
        bool changed = true;
        while (changed)
        {
            changed = false;
            foreach (var d in active.Values.ToList())
            {
                d.MissingDeps.Clear();
                foreach (var (depId, range) in d.Candidate.Manifest.Dependencies)
                {
                    if (string.Equals(depId, ModManifest.ManagerId, StringComparison.OrdinalIgnoreCase))
                    {
                        if (managerVersion != null && !range.IsSatisfiedBy(managerVersion))
                            d.MissingDeps.Add(new MissingDep { Id = depId, Range = range.Text, Problem = Classify(range, managerVersion), Found = managerVersion.ToString() });
                        continue;
                    }
                    if (active.TryGetValue(depId, out var dep))
                    {
                        var v = dep.Candidate.Manifest.Version;
                        if (!range.IsSatisfiedBy(v))
                            d.MissingDeps.Add(new MissingDep { Id = depId, Range = range.Text, Problem = Classify(range, v), Found = v.ToString() });
                        continue;
                    }
                    if (byId.TryGetValue(depId, out var other))
                        d.MissingDeps.Add(new MissingDep
                        {
                            Id = depId, Range = range.Text, Found = other.Candidate.Manifest.Version.ToString(),
                            Problem = !range.IsSatisfiedBy(other.Candidate.Manifest.Version) ? Classify(range, other.Candidate.Manifest.Version) : other.Status == ModStatus.Disabled ? DepProblem.Disabled : DepProblem.NotInstallable,
                        });
                    else d.MissingDeps.Add(new MissingDep { Id = depId, Range = range.Text, Problem = DepProblem.NotPresent });
                }
                if (d.MissingDeps.Count > 0)
                {
                    d.Status = ModStatus.MissingDependency;
                    d.Reason = "needs " + string.Join("; ", d.MissingDeps);
                    active.Remove(d.Candidate.Id);
                    changed = true;
                }
            }
        }
        return decisions;
    }

    /// <summary>TooOld if some later version would satisfy the range, else TooNew.</summary>
    static DepProblem Classify(VersionRange r, SemVer found)
    {
        foreach (var probe in new[] { new SemVer(found.Major, found.Minor, found.Patch + 1), new SemVer(found.Major, found.Minor + 1, 0), new SemVer(found.Major + 1, 0, 0), new SemVer(found.Major + 100, 0, 0) })
            if (r.IsSatisfiedBy(probe)) return DepProblem.TooOld;
        return DepProblem.TooNew;
    }

    /// <summary>Strongly connected components with more than one node (or a self-loop) in the dependency graph of active mods.</summary>
    static List<List<string>> FindCycles(Dictionary<string, ModDecision> active)
    {
        var cmp = StringComparer.OrdinalIgnoreCase;
        var index = new Dictionary<string, int>(cmp);
        var low = new Dictionary<string, int>(cmp);
        var onStack = new HashSet<string>(cmp);
        var stack = new Stack<string>();
        var result = new List<List<string>>();
        int next = 0;

        IEnumerable<string> Edges(string id) => active[id].Candidate.Manifest.Dependencies.Keys.Where(active.ContainsKey).Select(k => active[k].Candidate.Id);

        void Strong(string v)
        {
            index[v] = low[v] = next++;
            stack.Push(v); onStack.Add(v);
            foreach (var w in Edges(v))
            {
                if (!index.ContainsKey(w)) { Strong(w); low[v] = Math.Min(low[v], low[w]); }
                else if (onStack.Contains(w)) low[v] = Math.Min(low[v], index[w]);
            }
            if (low[v] == index[v])
            {
                var comp = new List<string>();
                string w;
                do { w = stack.Pop(); onStack.Remove(w); comp.Add(w); } while (!cmp.Equals(w, v));
                if (comp.Count > 1) { comp.Reverse(); result.Add(comp); }
            }
        }

        foreach (var id in active.Keys.OrderBy(k => k, cmp).ToList())
            if (!index.ContainsKey(id)) Strong(id);
        return result;
    }

    /// <summary>Ids of installed-or-installable mods that (directly or indirectly) depend on <paramref name="id"/>.</summary>
    public static List<string> Dependents(IEnumerable<ModDecision> decisions, string id)
    {
        var cmp = StringComparer.OrdinalIgnoreCase;
        var live = decisions.Where(d => d.Candidate.Valid && d.Status != ModStatus.Duplicate && d.Status != ModStatus.Disabled).ToList();
        var found = new List<string>();
        var queue = new Queue<string>(); queue.Enqueue(id);
        var seen = new HashSet<string>(cmp) { id };
        while (queue.Count > 0)
        {
            var cur = queue.Dequeue();
            foreach (var d in live)
                if (d.Candidate.Manifest.Dependencies.ContainsKey(cur) && seen.Add(d.Candidate.Id))
                { found.Add(d.Candidate.Id); queue.Enqueue(d.Candidate.Id); }
        }
        return found;
    }
}
