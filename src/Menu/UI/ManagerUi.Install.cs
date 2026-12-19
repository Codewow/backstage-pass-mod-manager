using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using BackstagePass.ModManager.Core;
using BackstagePass.ModManager.Mods;
using UnityEngine;

namespace BackstagePass.ModManager.UI;

/// <summary>"Install mod...": mod zips in the user's Downloads folder, or any path typed in.</summary>
internal sealed partial class ManagerUi
{
    float _instScroll;
    volatile List<ModCandidate> _downloads;
    volatile bool _scanningDownloads;
    string _downloadsFolder = "";
    string _installPath = "";
    ModCandidate _pathCandidate;

    void StartDownloadsScan()
    {
        if (_scanningDownloads) return;
        _scanningDownloads = true;
        Task.Run(() =>
        {
            try { _downloads = ModsModel.ScanDownloads(out var f); _downloadsFolder = f; }
            catch (Exception e) { Plugin.L.LogWarning("Scanning Downloads failed: " + e.Message); _downloads = new List<ModCandidate>(); }
            finally { _scanningDownloads = false; }
        });
    }

    void DrawInstall(Rect panel, Event e)
    {
        float x = panel.x + 30, y = panel.y + 25, w = panel.width - 60;
        _g.Text(new Rect(x, y, w - 200, 40), "Install a mod", _g.Title);
        float backY = y;
        y += 56;

        // typed path
        _g.Text(new Rect(x, y, 150, 40), "Zip or folder:", _g.Label);
        _installPath = _g.TextField(new Rect(x + 150, y, w - 150 - 290, 40), _installPath, "installpath");
        if (_g.Button(new Rect(x + w - 280, y, 130, 40), "Check")) _pathCandidate = string.IsNullOrWhiteSpace(_installPath) ? null : ModScanner.Inspect(_installPath.Trim().Trim('"'));
        if (_g.Button(new Rect(x + w - 140, y, 140, 40), "Install", enabled: !string.IsNullOrWhiteSpace(_installPath)))
            Install(ModScanner.Inspect(_installPath.Trim().Trim('"')));
        y += 48;
        if (_pathCandidate != null) { DrawCandidate(new Rect(x, y, w, 80), _pathCandidate, withButton: false); y += 88; }

        _g.Text(new Rect(x, y, w, 30), $"Mod zips in {(_downloadsFolder.Length > 0 ? _downloadsFolder : "Downloads")}:", _g.Header);
        if (_g.Button(new Rect(x + w - 140, y - 4, 140, 36), "Rescan", enabled: !_scanningDownloads)) StartDownloadsScan();
        y += 40;
        var list = _downloads;
        if (list == null || _scanningDownloads) { _g.Text(new Rect(x, y, w, 30), "Looking for mod zips...", _g.Label, Dim); }
        else if (list.Count == 0) _g.Text(new Rect(x, y, w, 60), "No mod zips found there (a mod zip has backstage-mod.json inside). Type the path of a zip above, or drop it into the Mods folder.", _g.Wrap, Dim);
        else
        {
            var view = new Rect(x, y, w, panel.yMax - 50 - y);
            const float rowH = 104;
            if (e.type == EventType.ScrollWheel && view.Contains(e.mousePosition)) _instScroll += e.delta.y * 30;
            int clip = _g.BeginClip(view);
            float ry = y - _instScroll;
            foreach (var c in list) { DrawCandidate(new Rect(x, ry, w, rowH - 8), c, withButton: true); ry += rowH; }
            _g.EndClip();
            _g.ScrollToFocus(clip, view, ref _instScroll, list.Count * rowH);
        }
        if (_g.Button(new Rect(panel.xMax - 190, backY, 160, 40), "Back")) GoTo(Page.Mods);
    }

    void DrawCandidate(Rect r, ModCandidate c, bool withButton)
    {
        bool visible = _g.Clip is not Rect cl || (r.y >= cl.y - 1 && r.yMax <= cl.yMax + 1);
        if (visible) _g.Fill(r, new Color(1, 1, 1, 0.04f));
        var m = c.Manifest;
        var installed = ModsModel.Current?.Rows.FirstOrDefault(x => m != null && string.Equals(x.Id, m.Id, StringComparison.OrdinalIgnoreCase) && x.Candidate != null && x.Decision.Status != ModStatus.Duplicate);
        _g.Text(new Rect(r.x + 12, r.y + 4, r.width - 200, 28), m != null ? $"{m.Name}  {m.Version}" + (m.Author.Length > 0 ? $"   by {m.Author}" : "") : c.SourceName, _g.Bold);
        string line2 = m == null ? "" : c.Summary() + (m.Dependencies.Count > 0 ? "   needs: " + string.Join(", ", m.Dependencies.Select(d => $"{d.Key} {d.Value}")) : "");
        _g.Text(new Rect(r.x + 12, r.y + 32, r.width - 200, 24), line2, _g.Small);
        string line3; Color col;
        if (!c.Valid) { line3 = "Cannot install: " + string.Join("; ", c.Errors); col = Bad; }
        else if (installed != null)
        {
            int cmp = m.Version.CompareTo(installed.Candidate.Manifest.Version);
            line3 = cmp > 0 ? $"Update: you have {installed.Version}" : cmp == 0 ? "Already installed (same version)" : $"Older than the installed {installed.Version}";
            col = cmp > 0 ? Info : Dim;
        }
        else { line3 = c.SourceName + (m.Description.Length > 0 ? "  -  " + m.Description : ""); col = Dim; }
        _g.Text(new Rect(r.x + 12, r.y + 58, r.width - 200, 24), line3, _g.Small, col);
        if (withButton && _g.Button(new Rect(r.xMax - 170, r.y + 22, 160, 44), installed != null && c.Valid && m.Version > installed.Candidate.Manifest.Version ? "Update" : "Install", enabled: c.Valid))
            Install(c);
    }

    void Install(ModCandidate c)
    {
        if (!c.Valid) { Modal($"{c.SourceName} can't be installed:\n  " + string.Join("\n  ", c.Errors.DefaultIfEmpty("not a mod"))); return; }
        string dst;
        try { dst = ModsModel.Install(c.SourcePath, out c); }
        catch (Exception ex) { Modal("Install failed: " + ex.Message); return; }
        var m = c.Manifest;
        // dependencies: offer to enable disabled ones that are in Mods\, name the missing ones
        var snap = ModsModel.Current;
        var state = Json.Load<ManagerState>(Plugin.Layout.StatePath, out _);
        if (state.IsDisabled(m.Id)) { state.SetEnabled(m.Id, true); Json.Save(Plugin.Layout.StatePath, state); }
        var others = snap?.Decisions.Select(d => d.Candidate).Where(x => !string.Equals(x.Id, m.Id, StringComparison.OrdinalIgnoreCase)).ToList() ?? new List<ModCandidate>();
        var newCand = ModScanner.Inspect(dst);
        var sim = Resolver.Resolve(others.Append(newCand), state.Disabled, ManagerInfo.SemVersion).First(d => d.Candidate == newCand);
        var disabledDeps = sim.MissingDeps.Where(d => d.Problem == DepProblem.Disabled).Select(d => d.Id).ToList();
        var missing = sim.MissingDeps.Where(d => d.Problem != DepProblem.Disabled).ToList();
        string what = $"Installed {m.Name} {m.Version}";
        var ids = new List<string> { m.Id };
        if (disabledDeps.Count > 0)
            Modal($"{what}.\n\nIt needs {string.Join(", ", disabledDeps.Select(NameOf))}, which {(disabledDeps.Count == 1 ? "is" : "are")} disabled. Enable {(disabledDeps.Count == 1 ? "it" : "them")} too?",
                ("Enable", () => SetEnabled(disabledDeps, true)), ("No", null));
        else if (missing.Count > 0)
            Modal($"{what}.\n\nIt also needs:\n  " + string.Join("\n  ", missing) + "\n\nInstall those too; until then it stays inactive.");
        GoTo(Page.Mods);
        AfterChange(ids, what, hasCode: newCand.PluginFiles.Count > 0, hasContent: m.HasContent);
    }
}
