using System;
using System.Collections.Generic;
using System.Globalization;

namespace BackstagePass.ModManager.Core;

/// <summary>Semantic version (https://semver.org): MAJOR.MINOR.PATCH[-prerelease][+build]. Build metadata is ignored for ordering.</summary>
public sealed class SemVer : IComparable<SemVer>, IEquatable<SemVer>
{
    public int Major { get; }
    public int Minor { get; }
    public int Patch { get; }
    /// <summary>Dot-separated prerelease identifiers (empty for a release).</summary>
    public string[] Pre { get; }
    public string Build { get; }

    public SemVer(int major, int minor, int patch, string[] pre = null, string build = null)
    {
        Major = major; Minor = minor; Patch = patch;
        Pre = pre ?? Array.Empty<string>();
        Build = build ?? "";
    }

    public static readonly SemVer Zero = new(0, 0, 0);

    public bool IsPrerelease => Pre.Length > 0;

    /// <summary>
    /// Strict parse (what manifests must use). With <paramref name="loose"/> a leading "v", missing minor/patch
    /// ("1.2" = 1.2.0) and a fourth numeric part ("1.2.3.0", as in assembly versions) are accepted too.
    /// </summary>
    public static bool TryParse(string s, out SemVer v, bool loose = false)
    {
        v = null;
        if (string.IsNullOrWhiteSpace(s)) return false;
        s = s.Trim();
        if (loose && (s[0] == 'v' || s[0] == 'V')) s = s.Substring(1);
        string build = null, pre = null;
        int plus = s.IndexOf('+');
        if (plus >= 0) { build = s.Substring(plus + 1); s = s.Substring(0, plus); if (!ValidIdents(build, false)) return false; }
        int dash = s.IndexOf('-');
        if (dash >= 0) { pre = s.Substring(dash + 1); s = s.Substring(0, dash); if (!ValidIdents(pre, true)) return false; }
        var parts = s.Split('.');
        if (parts.Length != 3 && !(loose && parts.Length >= 1 && parts.Length <= 4)) return false;
        var nums = new int[3];
        for (int i = 0; i < parts.Length; i++)
        {
            if (!NumericPart(parts[i], loose, out int n)) return false;
            if (i < 3) nums[i] = n;
        }
        v = new SemVer(nums[0], nums[1], nums[2], pre?.Split('.'), build);
        return true;
    }

    public static SemVer Parse(string s, bool loose = false) =>
        TryParse(s, out var v, loose) ? v : throw new FormatException($"'{s}' is not a valid version (expected MAJOR.MINOR.PATCH, e.g. 1.0.0)");

    static bool NumericPart(string p, bool loose, out int n)
    {
        n = 0;
        if (p.Length == 0) return false;
        foreach (var c in p) if (c < '0' || c > '9') return false;
        if (!loose && p.Length > 1 && p[0] == '0') return false;   // no leading zeros
        return int.TryParse(p, NumberStyles.None, CultureInfo.InvariantCulture, out n);
    }

    static bool ValidIdents(string s, bool pre)
    {
        if (s.Length == 0) return false;
        foreach (var id in s.Split('.'))
        {
            if (id.Length == 0) return false;
            bool numeric = true;
            foreach (var c in id)
            {
                if (!(((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9')) || c == '-')) return false;
                if (c < '0' || c > '9') numeric = false;
            }
            if (pre && numeric && id.Length > 1 && id[0] == '0') return false;
        }
        return true;
    }

    public int CompareTo(SemVer o)
    {
        if (o is null) return 1;
        int c = Major.CompareTo(o.Major); if (c != 0) return c;
        c = Minor.CompareTo(o.Minor); if (c != 0) return c;
        c = Patch.CompareTo(o.Patch); if (c != 0) return c;
        if (Pre.Length == 0) return o.Pre.Length == 0 ? 0 : 1;
        if (o.Pre.Length == 0) return -1;
        for (int i = 0; i < Math.Min(Pre.Length, o.Pre.Length); i++)
        {
            bool an = int.TryParse(Pre[i], NumberStyles.None, CultureInfo.InvariantCulture, out int a);
            bool bn = int.TryParse(o.Pre[i], NumberStyles.None, CultureInfo.InvariantCulture, out int b);
            if (an && bn) c = a.CompareTo(b);
            else if (an) c = -1;
            else if (bn) c = 1;
            else c = string.CompareOrdinal(Pre[i], o.Pre[i]);
            if (c != 0) return Math.Sign(c);
        }
        return Pre.Length.CompareTo(o.Pre.Length);
    }

    public bool Equals(SemVer o) => o is not null && CompareTo(o) == 0;
    public override bool Equals(object obj) => obj is SemVer v && Equals(v);
    public override int GetHashCode() => HashCode.Combine(Major, Minor, Patch, string.Join(".", Pre));
    public static bool operator <(SemVer a, SemVer b) => a.CompareTo(b) < 0;
    public static bool operator >(SemVer a, SemVer b) => a.CompareTo(b) > 0;
    public static bool operator <=(SemVer a, SemVer b) => a.CompareTo(b) <= 0;
    public static bool operator >=(SemVer a, SemVer b) => a.CompareTo(b) >= 0;

    public override string ToString() =>
        $"{Major}.{Minor}.{Patch}" + (Pre.Length > 0 ? "-" + string.Join(".", Pre) : "") + (Build.Length > 0 ? "+" + Build : "");
}

/// <summary>
/// npm-style version range. Supported: <c>*</c>, exact <c>1.2.3</c> / <c>=1.2.3</c>, comparators <c>&gt;= &gt; &lt;= &lt;</c>,
/// caret <c>^1.2.3</c>, tilde <c>~1.2.3</c>, partial / x versions <c>1</c>, <c>1.2</c>, <c>1.x</c>, hyphen ranges
/// <c>1.0.0 - 2.0.0</c>, space-separated AND, and <c>||</c> OR. Prerelease versions are compared by plain precedence.
/// </summary>
public sealed class VersionRange
{
    readonly List<List<(string Op, SemVer V)>> _sets;
    public string Text { get; }

    VersionRange(string text, List<List<(string, SemVer)>> sets) { Text = text; _sets = sets; }

    public static readonly VersionRange Any = new("*", new() { new() });

    public bool IsSatisfiedBy(SemVer v)
    {
        foreach (var set in _sets)
        {
            bool ok = true;
            foreach (var (op, x) in set)
            {
                int c = v.CompareTo(x);
                ok = op switch { ">=" => c >= 0, ">" => c > 0, "<=" => c <= 0, "<" => c < 0, _ => c == 0 };
                if (!ok) break;
            }
            if (ok) return true;
        }
        return false;
    }

    public override string ToString() => Text;

    public static VersionRange Parse(string s) =>
        TryParse(s, out var r, out var err) ? r : throw new FormatException(err);

    public static bool TryParse(string s, out VersionRange range, out string error)
    {
        range = null; error = null;
        if (s == null) { error = "empty version range"; return false; }
        var text = s.Trim();
        var sets = new List<List<(string, SemVer)>>();
        foreach (var alt in text.Split("||"))
        {
            var set = new List<(string, SemVer)>();
            var tokens = Tokenize(alt);
            if (tokens.Count == 0) { if (text.Length > 0 && alt.Trim().Length == 0 && text.Contains("||")) { error = $"'{s}': empty alternative"; return false; } sets.Add(set); continue; }
            // hyphen range: A - B
            if (tokens.Count == 3 && tokens[1] == "-")
            {
                if (!Partial(tokens[0], out var lo, out int loParts) || !Partial(tokens[2], out var hi, out int hiParts)) { error = $"'{s}': bad hyphen range"; return false; }
                set.Add((">=", lo));
                if (hiParts == 3) set.Add(("<=", hi)); else set.Add(("<", Bump(hi, hiParts)));
                sets.Add(set);
                continue;
            }
            foreach (var tok in tokens)
                if (!AddComparator(tok, set, out error)) { error = $"'{s}': {error}"; return false; }
            sets.Add(set);
        }
        range = new VersionRange(text.Length == 0 ? "*" : text, sets);
        return true;
    }

    static List<string> Tokenize(string alt)
    {
        var raw = alt.Replace(",", " ").Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
        var list = new List<string>();
        for (int i = 0; i < raw.Length; i++)
        {
            var t = raw[i];
            // ">= 1.0.0" -> ">=1.0.0"
            if ((t == ">=" || t == "<=" || t == ">" || t == "<" || t == "=" || t == "^" || t == "~") && i + 1 < raw.Length) { list.Add(t + raw[++i]); continue; }
            list.Add(t);
        }
        return list;
    }

    static bool AddComparator(string tok, List<(string, SemVer)> set, out string error)
    {
        error = null;
        string op = "";
        foreach (var o in new[] { ">=", "<=", ">", "<", "=", "^", "~" })
            if (tok.StartsWith(o, StringComparison.Ordinal)) { op = o; tok = tok.Substring(o.Length); break; }
        if (tok == "") return Fail(out error, "missing version after '" + op + "'");
        if (tok == "*" || tok == "x" || tok == "X")
        {
            if (op == "<" || op == ">") set.Add(("<", SemVer.Zero));   // "<*" / ">*" match nothing
            return true;
        }
        if (!Partial(tok, out var v, out int parts)) return Fail(out error, $"'{tok}' is not a version");
        switch (op)
        {
            case "^":
                set.Add((">=", v));
                if (v.Major > 0 || parts == 1) set.Add(("<", new SemVer(v.Major + 1, 0, 0)));
                else if (v.Minor > 0 || parts == 2) set.Add(("<", new SemVer(0, v.Minor + 1, 0)));
                else set.Add(("<", new SemVer(0, 0, v.Patch + 1)));
                break;
            case "~":
                set.Add((">=", v));
                set.Add(("<", parts == 1 ? new SemVer(v.Major + 1, 0, 0) : new SemVer(v.Major, v.Minor + 1, 0)));
                break;
            case "":
            case "=":
                if (parts == 3) set.Add(("=", v));
                else { set.Add((">=", v)); set.Add(("<", Bump(v, parts))); }
                break;
            case ">=": set.Add((">=", v)); break;
            case "<": set.Add(("<", v)); break;
            case ">": set.Add(parts == 3 ? (">", v) : (">=", Bump(v, parts))); break;
            case "<=": set.Add(parts == 3 ? ("<=", v) : ("<", Bump(v, parts))); break;
        }
        return true;
    }

    static bool Fail(out string error, string msg) { error = msg; return false; }

    static SemVer Bump(SemVer v, int parts) => parts switch
    {
        1 => new SemVer(v.Major + 1, 0, 0),
        2 => new SemVer(v.Major, v.Minor + 1, 0),
        _ => new SemVer(v.Major, v.Minor, v.Patch + 1),
    };

    /// <summary>Parses "1", "1.2", "1.x", "1.2.*" or a full version. <paramref name="parts"/> = number of specified numeric parts.</summary>
    static bool Partial(string s, out SemVer v, out int parts)
    {
        v = null; parts = 0;
        if (s.StartsWith("v", StringComparison.OrdinalIgnoreCase)) s = s.Substring(1);
        if (SemVer.TryParse(s, out v)) { parts = 3; return true; }
        var p = s.Split('.');
        if (p.Length > 3) return false;
        var n = new int[3];
        for (int i = 0; i < p.Length; i++)
        {
            if (p[i] == "x" || p[i] == "X" || p[i] == "*") { for (int j = i + 1; j < p.Length; j++) if (!(p[j] == "x" || p[j] == "X" || p[j] == "*")) return false; break; }
            if (!int.TryParse(p[i], NumberStyles.None, CultureInfo.InvariantCulture, out n[i])) return false;
            parts++;
        }
        if (parts == 0) return false;
        v = new SemVer(n[0], n[1], n[2]);
        return true;
    }
}
