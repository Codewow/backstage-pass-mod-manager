using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using BepInEx.Configuration;
using UnityEngine;

namespace BackstagePass.ModManager.UI;

/// <summary>Per-mod settings: every BepInEx ConfigFile entry of the mod's loaded plugins, edited with buttons and text fields.</summary>
internal sealed partial class ManagerUi
{
    float _setScroll;
    readonly Dictionary<ConfigEntryBase, string> _edit = new();
    readonly Dictionary<ConfigEntryBase, string> _editError = new();

    void DrawSettings(Rect panel, Event e)
    {
        var row = _settingsRow;
        float x = panel.x + 30, y = panel.y + 25, w = panel.width - 60;
        if (row == null) { GoTo(Page.Mods); return; }
        _g.Text(new Rect(x, y, w - 200, 40), $"{row.Name} - settings", _g.Title);
        float backY = y;
        y += 50;
        _g.Text(new Rect(x, y, w, 24), "Changes are saved right away. Some settings only take effect after a restart (it depends on the mod).", _g.Small, Dim);
        y += 34;

        // flatten: headers + entries
        var items = new List<(string Header, ConfigEntryBase Entry, ConfigFile File)>();
        foreach (var p in row.Loaded)
        {
            var cfg = Mods.ModsModel.ConfigOf(p);
            items.Add(($"{p.Metadata?.Name} {p.Metadata?.Version}   ({System.IO.Path.GetFileName(cfg?.ConfigFilePath ?? "no config file")})", null, cfg));
            if (cfg == null) continue;
            string section = null;
            foreach (var def in cfg.Keys.OrderBy(k => k.Section, StringComparer.OrdinalIgnoreCase).ThenBy(k => k.Key, StringComparer.OrdinalIgnoreCase).ToList())
            {
                if (def.Section != section) { section = def.Section; items.Add(("[" + section + "]", null, null)); }
                items.Add((null, cfg[def], cfg));
            }
        }

        var view = new Rect(x, y, w, panel.yMax - 50 - y);
        if (e.type == EventType.ScrollWheel && view.Contains(e.mousePosition)) _setScroll += e.delta.y * 30;
        int clip = _g.BeginClip(view);
        float ry = y - _setScroll, total = 0;
        foreach (var it in items)
        {
            float h = it.Entry == null ? 40 : 74;
            if (it.Entry == null) _g.Text(new Rect(x, ry + 6, w, 30), it.Header, it.Header.StartsWith("[") ? _g.Bold : _g.Header, it.Header.StartsWith("[") ? Info : (Color?)null);
            else DrawEntry(new Rect(x, ry, w, h - 6), it.Entry, it.File);
            ry += h; total += h;
        }
        _g.EndClip();
        _g.ScrollToFocus(clip, view, ref _setScroll, total);
        if (_g.Button(new Rect(panel.xMax - 190, backY, 160, 40), "Back")) GoTo(Page.Mods);
    }

    void DrawEntry(Rect r, ConfigEntryBase entry, ConfigFile file)
    {
        bool visible = _g.Clip is not Rect c || (r.y >= c.y - 1 && r.yMax <= c.yMax + 1);
        if (visible) _g.Fill(r, new Color(1, 1, 1, 0.035f));
        var t = entry.SettingType;
        var desc = entry.Description?.Description ?? "";
        var av = entry.Description?.AcceptableValues;
        float ctrlW = 520, cx = r.xMax - ctrlW - 10, cy = r.y + 8, ch = 40;
        _g.Text(new Rect(r.x + 12, r.y + 4, r.width - ctrlW - 40, 28), entry.Definition.Key, _g.Bold);
        _g.Text(new Rect(r.x + 12, r.y + 32, r.width - ctrlW - 40, 36), desc.Replace('\n', ' '), _g.Small, Dim);

        try
        {
            object v = entry.BoxedValue;
            if (t == typeof(bool))
            {
                bool b = v is bool bb && bb;
                if (_g.Button(new Rect(cx, cy, 160, ch), b ? "On" : "Off", on: b)) Set(entry, file, !b);
            }
            else if (t.IsEnum || av != null && IsList(av))
            {
                var values = t.IsEnum ? Enum.GetValues(t).Cast<object>().ToList() : ListValues(av);
                int i = Math.Max(0, values.FindIndex(o => Equals(o, v)));
                if (_g.Button(new Rect(cx, cy, 50, ch), "<") && values.Count > 0) Set(entry, file, values[(i - 1 + values.Count) % values.Count]);
                _g.Text(new Rect(cx + 56, cy, 300, ch), Convert.ToString(v, CultureInfo.InvariantCulture), _g.Center);
                if (_g.Button(new Rect(cx + 362, cy, 50, ch), ">") && values.Count > 0) Set(entry, file, values[(i + 1) % values.Count]);
            }
            else if (av != null && IsRange(av, out var min, out var max) && IsNumber(t))
            {
                double cur = Convert.ToDouble(v, CultureInfo.InvariantCulture);
                double step = IsInteger(t) ? 1 : Nice((max - min) / 20);
                if (_g.Button(new Rect(cx, cy, 50, ch), "-")) Set(entry, file, Convert.ChangeType(Math.Max(min, Math.Round((cur - step) / step) * step), t, CultureInfo.InvariantCulture));
                DrawTextEditor(new Rect(cx + 56, cy, 200, ch), entry, file, applyWidth: 0);
                if (_g.Button(new Rect(cx + 262, cy, 50, ch), "+")) Set(entry, file, Convert.ChangeType(Math.Min(max, Math.Round((cur + step) / step) * step), t, CultureInfo.InvariantCulture));
                _g.Text(new Rect(cx + 318, cy, 100, ch), $"{min.ToString(CultureInfo.InvariantCulture)}..{max.ToString(CultureInfo.InvariantCulture)}", _g.Small, Dim);
            }
            else DrawTextEditor(new Rect(cx, cy, 340, ch), entry, file, applyWidth: 70);

            bool isDefault = Equals(entry.BoxedValue, entry.DefaultValue);
            if (_g.Button(new Rect(r.xMax - 100, cy, 90, ch), "Default", enabled: !isDefault)) Set(entry, file, entry.DefaultValue);
            if (_editError.TryGetValue(entry, out var err)) _g.Text(new Rect(cx, r.yMax - 22, ctrlW, 20), err, _g.Small, Bad);
        }
        catch (Exception ex)
        {
            _g.Text(new Rect(cx, cy, ctrlW, ch), "cannot edit: " + ex.Message, _g.Small, Bad);
        }
    }

    /// <summary>Text field with "Set" (or Enter): validated through BepInEx's own converter and the entry's acceptable values.</summary>
    void DrawTextEditor(Rect r, ConfigEntryBase entry, ConfigFile file, float applyWidth)
    {
        var name = "cfg:" + entry.ConfigFile?.ConfigFilePath + ":" + entry.Definition.Section + ":" + entry.Definition.Key;
        if (!_edit.TryGetValue(entry, out var text) || FocusedName() != name && GUIUtility.keyboardControl == 0) text = entry.GetSerializedValue();
        float fw = r.width - (applyWidth > 0 ? applyWidth + 6 : 0);
        var ev = Event.current;
        bool enter = ev.type == EventType.KeyDown && (ev.keyCode == KeyCode.Return || ev.keyCode == KeyCode.KeypadEnter) && FocusedName() == name;
        text = _g.TextField(new Rect(r.x, r.y, fw, r.height), text, name);
        _edit[entry] = text;
        bool apply = applyWidth > 0 && _g.Button(new Rect(r.x + fw + 6, r.y, applyWidth, r.height), "Set");
        if (enter) { apply = true; ev.Use(); GUIUtility.keyboardControl = 0; }
        if (!apply) return;
        object val;
        try { val = TomlTypeConverter.ConvertToValue(text, entry.SettingType); }
        catch (Exception ex) { _editError[entry] = $"not a valid {entry.SettingType.Name}: {ex.GetBaseException().Message}"; return; }
        var av = entry.Description?.AcceptableValues;
        if (av != null && !av.IsValid(val)) { _editError[entry] = "not allowed: " + av.ToDescriptionString().Replace("# ", "").Trim(); return; }
        Set(entry, file, val);
    }

    void Set(ConfigEntryBase entry, ConfigFile file, object value)
    {
        try
        {
            entry.BoxedValue = value;
            if (file != null && !file.SaveOnConfigSet) file.Save();
            _editError.Remove(entry);
            _edit.Remove(entry);
        }
        catch (Exception ex) { _editError[entry] = "could not set: " + ex.GetBaseException().Message; }
    }

    static string FocusedName()
    {
        try { return GUI.GetNameOfFocusedControl() ?? ""; } catch { return ""; }
    }

    static bool IsNumber(Type t) => t == typeof(int) || t == typeof(long) || t == typeof(short) || t == typeof(byte) || t == typeof(float) || t == typeof(double) || t == typeof(decimal) || t == typeof(uint) || t == typeof(ulong) || t == typeof(ushort) || t == typeof(sbyte);
    static bool IsInteger(Type t) => IsNumber(t) && t != typeof(float) && t != typeof(double) && t != typeof(decimal);

    static double Nice(double step)
    {
        if (step <= 0 || double.IsNaN(step)) return 0.1;
        var p = Math.Pow(10, Math.Floor(Math.Log10(step)));
        var m = step / p;
        return (m < 1.5 ? 1 : m < 3.5 ? 2 : m < 7.5 ? 5 : 10) * p;
    }

    static bool IsList(AcceptableValueBase av) =>
        av.GetType().IsGenericType && av.GetType().GetGenericTypeDefinition() == typeof(AcceptableValueList<>);

    static List<object> ListValues(AcceptableValueBase av) =>
        ((IEnumerable)av.GetType().GetProperty("AcceptableValues").GetValue(av)).Cast<object>().ToList();

    static bool IsRange(AcceptableValueBase av, out double min, out double max)
    {
        min = max = 0;
        var t = av.GetType();
        if (!t.IsGenericType || t.GetGenericTypeDefinition() != typeof(AcceptableValueRange<>)) return false;
        min = Convert.ToDouble(t.GetProperty("MinValue").GetValue(av), CultureInfo.InvariantCulture);
        max = Convert.ToDouble(t.GetProperty("MaxValue").GetValue(av), CultureInfo.InvariantCulture);
        return true;
    }
}
