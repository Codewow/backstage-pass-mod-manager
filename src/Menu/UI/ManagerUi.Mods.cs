using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using BackstagePass.ModManager.Core;
using BackstagePass.ModManager.Mods;
using UnityEngine;

namespace BackstagePass.ModManager.UI;

internal sealed partial class ManagerUi
{
    float _modsScroll;
    ModRow _settingsRow;

    void DrawMods(Rect panel, Event e)
    {
        var snap = ModsModel.Current;
        float x = panel.x + 30, y = panel.y + 25, w = panel.width - 60;
        _g.Text(new Rect(x, y, 400, 40), "Mods", _g.Title);

        // header buttons (left to right = focus order)
        float bx = panel.xMax - 30 - (170 + 200 + 160 + 120 + 120 + 4 * 10);
        if (_g.Button(new Rect(bx, y, 170, 40), "Install mod...")) { GoTo(Page.Install); return; }
        bx += 180;
        if (_g.Button(new Rect(bx, y, 200, 40), "Check for updates", enabled: snap != null))
        {
            int n = UpdateChecker.CheckAll(snap);
            Toast(n > 0 ? $"Checking {n} mod(s) for updates..." : "Nothing new to check (each mod is checked once per session; only mods with an update source).");
        }
        bx += 210;
        if (_g.Button(new Rect(bx, y, 160, 40), "Open folder")) OpenModsFolder();
        bx += 170;
        if (_g.Button(new Rect(bx, y, 120, 40), "Tools")) { GoTo(Page.Hub); return; }
        bx += 130;
        if (_g.Button(new Rect(bx, y, 120, 40), "Close")) { Hide(); return; }
        y += 58;

        // restart banner
        bool restart = snap != null && (snap.RestartNeeded || ModsModel.SongsNeedRestart);
        if (restart)
        {
            var br = new Rect(x, y, w, 50);
            _g.Fill(br, new Color(0.45f, 0.3f, 0.05f, 0.9f));
            _g.Text(new Rect(br.x + 14, br.y, br.width - 260, br.height), "Restart needed: code mods (plugins) load when the game starts, so your changes apply after a restart.", _g.Bold);
            if (_g.Button(new Rect(br.xMax - 230, br.y + 6, 220, 38), "Restart game", tint: Warn)) ConfirmRestart();
            y += 60;
        }

        var msgs = new List<string>();
        if (snap != null) msgs.AddRange(snap.Messages);
        if (ModsModel.Startup != null) msgs.AddRange(ModsModel.Startup.Messages);
        foreach (var m in msgs.Distinct().Take(3)) { _g.Text(new Rect(x, y, w, 24), "! " + m, _g.Small, Warn); y += 24; }

        if (snap == null) { _g.Text(new Rect(x, y, w, 30), "Reading the Mods folder...", _g.Label, Dim); return; }
        if (snap.Rows.Count == 0)
        {
            _g.Text(new Rect(x, y, w, 60), $"No mods yet. Drop mod zips into {Plugin.Layout.ModsDir} and restart the game, or use \"Install mod...\".", _g.Wrap);
            return;
        }

        var view = new Rect(x, y, w, panel.yMax - 50 - y);
        const float rowH = 92;
        if (e.type == EventType.ScrollWheel && view.Contains(e.mousePosition)) _modsScroll += e.delta.y * 30;
        int clip = _g.BeginClip(view);
        float ry = y - _modsScroll;
        foreach (var row in snap.Rows)
        {
            DrawModRow(new Rect(x, ry, w, rowH - 8), row);
            ry += rowH;
        }
        _g.EndClip();
        _g.ScrollToFocus(clip, view, ref _modsScroll, snap.Rows.Count * rowH);
    }

    void DrawModRow(Rect r, ModRow row)
    {
        bool visible = _g.Clip is not Rect c || (r.y >= c.y - 1 && r.yMax <= c.yMax + 1);
        if (visible) _g.Fill(r, new Color(1, 1, 1, 0.04f));
        var (status, color) = StatusOf(row);
        _g.Text(new Rect(r.x + 12, r.y + 6, r.width - 560, 28), $"{row.Name ?? row.Id}  {row.Version}" + (!string.IsNullOrEmpty(row.Author) ? $"   by {row.Author}" : ""), _g.Bold);
        _g.Text(new Rect(r.x + 12, r.y + 34, r.width - 560, 24), status, _g.Small, color);
        var sub = row.Unmanaged ? (row.Source ?? "") : $"{row.Source}   ({row.Id})" + (row.Candidate != null ? "   " + row.Candidate.Summary() : "");
        _g.Text(new Rect(r.x + 12, r.y + 58, r.width - 560, 22), sub, _g.Small, Dim);

        float bx = r.xMax - 10, by = r.y + 20, bh = 42;
        var upd = UpdateChecker.Get(row.Id);
        if (!row.Unmanaged && row.Candidate != null)
        {
            bx -= 110; if (_g.Button(new Rect(bx, by, 100, bh), "Remove")) AskRemove(row);
        }
        if (upd?.State == UpdateState.Available && upd.AssetUrl != null)
        {
            bx -= 130; if (_g.Button(new Rect(bx, by, 120, bh), "Update", tint: Info)) UpdateChecker.Download(row, Toast);
        }
        bx -= 120; if (_g.Button(new Rect(bx, by, 110, bh), "Settings", enabled: row.Loaded?.Count > 0)) { _settingsRow = row; GoTo(Page.Settings); return; }
        if (!row.Unmanaged && row.Candidate?.Manifest != null && row.Decision?.Status != ModStatus.Duplicate)
        {
            bx -= 120;
            if (_g.Button(new Rect(bx, by, 110, bh), row.Enabled ? "Disable" : "Enable", on: row.Enabled)) ToggleEnabled(row);
        }
    }

    static (string, Color) StatusOf(ModRow row)
    {
        var upd = UpdateChecker.Get(row.Id);
        string updText = upd == null ? "" : upd.State switch
        {
            UpdateState.Available => "   - " + upd.Message,
            UpdateState.Downloaded or UpdateState.Downloading or UpdateState.Failed or UpdateState.Checking => "   - " + upd.Message,
            UpdateState.UpToDate => "   - up to date",
            _ => "   - " + upd.Message,
        };
        if (row.IsManager) return ("Active (mod manager)" + updText, Ok);
        if (row.Unmanaged) return ("Active - installed manually, not managed (settings only)", Dim);
        if (row.Source == "(removed)") return ("Removed - its files are uninstalled when the game restarts", Warn);
        var d = row.Decision;
        string restart = row.PendingPlugin switch
        {
            PluginChange.Install => " - restart to load",
            PluginChange.Update => " - restart to apply the new version",
            PluginChange.Remove => " - restart to unload",
            _ => "",
        };
        switch (d.Status)
        {
            case ModStatus.Install:
                if (row.PendingPlugin != PluginChange.None) return ("Needs restart" + restart + updText, Warn);
                if (row.PendingContent) return ("Content not applied yet - " + (row.ContentOnly ? "use Enable/Disable or restart" : "restart") + updText, Warn);
                if (row.HasPlugins && row.Loaded.Count == 0) return ("Installed, but no plugin loaded - see BepInEx\\LogOutput.log" + updText, Warn);
                if (upd?.State == UpdateState.Available) return ("Active" + updText, Info);
                return ("Active" + updText, Ok);
            case ModStatus.Disabled:
                return ("Disabled" + (row.PendingPlugin == PluginChange.Remove || row.Loaded.Count > 0 ? " - still loaded until the game restarts" : "") + updText, Dim);
            case ModStatus.MissingDependency:
                return ("Missing dependency: " + string.Join("; ", d.MissingDeps) + restart, Bad);
            case ModStatus.Duplicate:
                return ("Duplicate: " + d.Reason, Warn);
            case ModStatus.Incompatible:
                return ("Incompatible: " + d.Reason + restart, Bad);
            case ModStatus.Cycle:
                return ("Error: " + d.Reason, Bad);
            default:
                return ("Error: " + d.Reason, Bad);
        }
    }

    // ------------------------------------------------------------------ actions

    void ToggleEnabled(ModRow row)
    {
        var snap = ModsModel.Current;
        if (row.Enabled)
        {
            var dependents = Resolver.Dependents(snap.Decisions, row.Id)
                .Where(id => snap.Rows.Any(r => string.Equals(r.Id, id, StringComparison.OrdinalIgnoreCase) && r.Enabled)).ToList();
            if (dependents.Count > 0)
            {
                var names = string.Join(", ", dependents.Select(NameOf));
                Modal($"{row.Name} is needed by: {names}.\n\nIf you disable it, those mods stop working too.",
                    ($"Disable all ({dependents.Count + 1})", () => SetEnabled(dependents.Prepend(row.Id).ToList(), false)),
                    ($"Disable only {row.Name}", () => SetEnabled(new List<string> { row.Id }, false)),
                    ("Cancel", null));
            }
            else SetEnabled(new List<string> { row.Id }, false);
            return;
        }

        // enabling: would its dependencies be met?
        var state = Json.Load<ManagerState>(Plugin.Layout.StatePath, out _);
        state.SetEnabled(row.Id, true);
        var sim = Resolver.Resolve(snap.Decisions.Select(d => d.Candidate), state.Disabled, ManagerInfo.SemVersion)
            .FirstOrDefault(d => d.Candidate == row.Candidate);
        if (sim != null && sim.Status == ModStatus.MissingDependency)
        {
            var enable = TransitiveDisabledDeps(snap, state, row);
            var unfixable = sim.MissingDeps.Where(m => m.Problem != DepProblem.Disabled && m.Problem != DepProblem.NotInstallable).ToList();
            if (enable.Count > 0 && unfixable.Count == 0)
            {
                Modal($"{row.Name} needs {string.Join(", ", enable.Select(NameOf))}, which {(enable.Count == 1 ? "is" : "are")} disabled.",
                    ("Enable all", () => SetEnabled(enable.Prepend(row.Id).ToList(), true)),
                    ($"Only {row.Name}", () => SetEnabled(new List<string> { row.Id }, true)),
                    ("Cancel", null));
            }
            else
            {
                Modal($"{row.Name} needs:\n  " + string.Join("\n  ", sim.MissingDeps) +
                      "\n\nGet the missing mod(s) (\"Install mod...\" or drop the zips into the Mods folder). It stays enabled and installs once they are there.",
                    ("Enable anyway", () => SetEnabled(enable.Prepend(row.Id).ToList(), true)),
                    ("Install mod...", () => { SetEnabled(enable.Prepend(row.Id).ToList(), true); GoTo(Page.Install); }),
                    ("Cancel", null));
            }
            return;
        }
        SetEnabled(new List<string> { row.Id }, true);
    }

    static List<string> TransitiveDisabledDeps(ModsSnapshot snap, ManagerState state, ModRow row)
    {
        var result = new List<string>();
        var queue = new Queue<ModCandidate>(); queue.Enqueue(row.Candidate);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { row.Id };
        while (queue.Count > 0)
        {
            var c = queue.Dequeue();
            foreach (var dep in c.Manifest.Dependencies.Keys)
            {
                if (!seen.Add(dep)) continue;
                var r = snap.Rows.FirstOrDefault(x => string.Equals(x.Id, dep, StringComparison.OrdinalIgnoreCase) && x.Candidate?.Valid == true && x.Decision.Status != ModStatus.Duplicate);
                if (r == null) continue;
                if (state.IsDisabled(dep)) result.Add(r.Id);
                queue.Enqueue(r.Candidate);
            }
        }
        return result;
    }

    static string NameOf(string id) =>
        ModsModel.Current?.Rows.FirstOrDefault(r => string.Equals(r.Id, id, StringComparison.OrdinalIgnoreCase))?.Name ?? id;

    void SetEnabled(List<string> ids, bool enabled)
    {
        try { ModsModel.SetEnabled(ids, enabled); }
        catch (Exception e) { Modal("Could not save: " + e.Message); return; }
        AfterChange(ids, (enabled ? "Enabled " : "Disabled ") + string.Join(", ", ids.Select(NameOf)));
    }

    /// <summary>Content-only changes apply now; anything with plugins needs a restart.</summary>
    void AfterChange(List<string> ids, string what, bool? hasCode = null, bool? hasContent = null)
    {
        var rows = ModsModel.Current?.Rows.Where(r => ids.Contains(r.Id, StringComparer.OrdinalIgnoreCase)).ToList() ?? new();
        bool code = hasCode ?? (rows.Count == 0 || rows.Any(r => r.HasPlugins || r.Loaded.Count > 0));
        bool content = hasContent ?? rows.Any(r => r.HasSongs || r.HasConfig);
        if (content) ModsModel.ApplyContentLive(msg => Toast(code ? $"{what}. {msg} Code changes apply after a restart." : $"{what}. {msg}"));
        else ModsModel.Refresh();
        if (!content) Toast(code ? $"{what}. Takes effect when the game restarts." : what + ".");
    }

    void AskRemove(ModRow row)
    {
        var snap = ModsModel.Current;
        var dependents = Resolver.Dependents(snap.Decisions, row.Id);
        var extra = dependents.Count > 0 ? $"\n\nThese mods need it and will stop working: {string.Join(", ", dependents.Select(NameOf))}." : "";
        Modal($"Remove {row.Name}?\n\nIts file ({row.Source}) is moved to Mods\\.removed (not deleted).{(row.HasPlugins ? " Its plugin is unloaded when the game restarts." : "")}{extra}",
            ("Remove", () =>
            {
                try
                {
                    ModsModel.MoveToRemoved(row.Candidate.SourcePath);
                    AfterChange(new List<string> { row.Id }, $"Removed {row.Name}");
                }
                catch (Exception e) { Modal("Could not remove: " + e.Message); }
            }),
            ("Cancel", null));
    }

    void ConfirmRestart()
    {
        Modal("Restart the game now?\n\nThe game closes and Steam starts it again in a few seconds. Unsaved progress in the current session is lost.",
            ("Restart", () =>
            {
                if (!Game.Restart.Now(out var err)) Modal("Could not restart automatically: " + err + "\n\nPlease close and start the game yourself.");
            }),
            ("Not now", null));
    }

    void OpenModsFolder()
    {
        try { Process.Start(new ProcessStartInfo(Plugin.Layout.ModsDir) { UseShellExecute = true }); }
        catch (Exception e) { Toast("Could not open the folder: " + e.Message); }
    }
}
