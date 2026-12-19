using System;
using System.Collections.Generic;
using System.Diagnostics;
using BackstagePass.ModManager.Core;
using BackstagePass.ModManager.Mods;
using UnityEngine;
using Key = UnityEngine.InputSystem.Key;
using Keyboard = UnityEngine.InputSystem.Keyboard;
using Gamepad = UnityEngine.InputSystem.Gamepad;

namespace BackstagePass.ModManager.UI;

/// <summary>
/// The overlay: tool list (hub), mod list, per-mod settings, install from Downloads. Drawn with IMGUI on a virtual
/// 1920x1080 canvas; usable with mouse, keyboard (arrows / Enter / Esc) and controller (d-pad / A / B).
/// </summary>
internal sealed partial class ManagerUi
{
    public static ManagerUi Instance;

    enum Page { Hub, Mods, Settings, Install }
    Page _page = Page.Mods;
    bool _visible;
    readonly Gui _g = new();
    float _scale = 1;
    readonly Stopwatch _clock = Stopwatch.StartNew();
    double Now => _clock.Elapsed.TotalSeconds;
    double _lastToggle = -10;
    UnityEngine.EventSystems.EventSystem _disabledEventSystem;
    string _lastError;

    // toast + modal
    string _toast; double _toastUntil;
    string _modalText;
    List<(string Label, Action Act)> _modalButtons;
    bool ModalOpen => _modalText != null;

    static readonly Color Ok = new(0.45f, 0.9f, 0.5f), Warn = new(1f, 0.78f, 0.3f), Bad = new(1f, 0.45f, 0.4f), Dim = new(0.65f, 0.67f, 0.7f), Info = new(0.5f, 0.8f, 1f);

    public ManagerUi()
    {
        try { ModsModel.Init(); } catch (Exception e) { Plugin.L.LogError("Mod list init failed: " + e); }
    }

    // ------------------------------------------------------------------ open / close

    /// <summary>Tool list: the native submenu when the main menu is showing, else the overlay.</summary>
    public void OpenHub(bool forceOverlay = false)
    {
        if (!forceOverlay && !_visible && Game.NativeMenu.MainMenuVisible && !Game.NativeMenu.SubmenuOpen)
        {
            Game.NativeMenu.OpenFromCode();
            return;
        }
        Show(Page.Hub);
    }

    public void OpenManager() => Show(Page.Mods);

    void Show(Page p)
    {
        GoTo(p);
        if (_visible) return;
        _visible = true;
        Game.InputBlock.Active = true;
        if (Plugin.BlockGameMouse.Value)
        {
            try
            {
                var es = UnityEngine.EventSystems.EventSystem.current;
                if (es != null && es.enabled) { es.enabled = false; _disabledEventSystem = es; }
            }
            catch (Exception e) { Plugin.L.LogWarning("Could not disable EventSystem: " + e.Message); }
        }
        ModsModel.Refresh();
    }

    void Hide()
    {
        _visible = false;
        _modalText = null;
        Game.InputBlock.Active = false;
        try { if (_disabledEventSystem != null) _disabledEventSystem.enabled = true; } catch { }
        _disabledEventSystem = null;
        GUIUtility.keyboardControl = 0;
    }

    void GoTo(Page p)
    {
        _page = p;
        _g.ResetFocus();
        GUIUtility.keyboardControl = 0;
        if (p == Page.Install) StartDownloadsScan();
    }

    void Back()
    {
        if (ModalOpen) { _modalText = null; return; }
        if (GUIUtility.keyboardControl != 0) { GUIUtility.keyboardControl = 0; return; }
        switch (_page)
        {
            case Page.Settings:
            case Page.Install: GoTo(Page.Mods); break;
            default: Hide(); break;
        }
    }

    public void Toast(string msg)
    {
        _toast = msg; _toastUntil = Now + 5;
        Plugin.L.LogInfo(msg);
    }

    void Modal(string text, params (string, Action)[] buttons)
    {
        _modalText = text;
        _modalButtons = new List<(string, Action)>(buttons);
        if (_modalButtons.Count == 0) _modalButtons.Add(("OK", null));
        _g.ResetFocus();
    }

    // ------------------------------------------------------------------ input

    public void Update()
    {
        try
        {
            if (HotkeyPressed())
            {
                if (Now - _lastToggle > 0.3)
                {
                    _lastToggle = Now;
                    if (_visible) Hide(); else Show(Page.Mods);
                }
            }
            if (!_visible) return;
            bool typing = GUIUtility.keyboardControl != 0;
            var kb = Keyboard.current;
            var gp = Gamepad.current;
            if (kb != null && !typing)
            {
                if (kb.upArrowKey.wasPressedThisFrame || kb.leftArrowKey.wasPressedThisFrame) _g.Move(-1);
                if (kb.downArrowKey.wasPressedThisFrame || kb.rightArrowKey.wasPressedThisFrame || kb.tabKey.wasPressedThisFrame) _g.Move(kb.shiftKey.isPressed && kb.tabKey.wasPressedThisFrame ? -1 : 1);
                if (kb.enterKey.wasPressedThisFrame || kb.numpadEnterKey.wasPressedThisFrame || kb.spaceKey.wasPressedThisFrame) _g.Confirm();
                if (kb.pageDownKey.wasPressedThisFrame) _g.Move(5);
                if (kb.pageUpKey.wasPressedThisFrame) _g.Move(-5);
            }
            if (kb != null && kb.escapeKey.wasPressedThisFrame) Back();
            if (gp != null)
            {
                if (gp.dpad.up.wasPressedThisFrame || gp.dpad.left.wasPressedThisFrame) _g.Move(-1);
                if (gp.dpad.down.wasPressedThisFrame || gp.dpad.right.wasPressedThisFrame) _g.Move(1);
                if (gp.leftShoulder.wasPressedThisFrame) _g.Move(-5);
                if (gp.rightShoulder.wasPressedThisFrame) _g.Move(5);
                if (gp.buttonSouth.wasPressedThisFrame) _g.Confirm();
                if (gp.buttonEast.wasPressedThisFrame) Back();
            }
        }
        catch (Exception e) { LogOnce("Update: " + e); }
    }

    bool HotkeyPressed()
    {
        try
        {
            var kb = Keyboard.current;
            if (kb == null) return false;
            if (!Enum.TryParse<Key>(Plugin.Hotkey.Value, true, out var k)) k = Key.F10;
            return kb[k].wasPressedThisFrame;
        }
        catch { return false; }
    }

    // ------------------------------------------------------------------ OnGUI

    public void OnGUI()
    {
        var e = Event.current;
        if (e == null) return;
        try
        {
            DrawToastOnly(e);
            if (!_visible) return;
            _g.EnsureStyles();
            _scale = Math.Max(0.4f, Screen.height / 1080f * Math.Clamp(Plugin.UiScale.Value, 0.5f, 2.5f));
            _g.W = Screen.width / _scale; _g.H = Screen.height / _scale;
            GUI.matrix = Matrix4x4.Scale(new Vector3(_scale, _scale, 1));
            _g.BeginPass(e);

            _g.Fill(new Rect(0, 0, _g.W, _g.H), new Color(0.03f, 0.03f, 0.05f, 0.88f));
            var panel = new Rect(Math.Max(20, (_g.W - 1500) / 2), 50, Math.Min(1500, _g.W - 40), _g.H - 100);
            _g.Fill(panel, new Color(0.09f, 0.09f, 0.12f, 0.97f));
            _g.Frame(panel, new Color(1f, 0.82f, 0.4f, 0.5f), 2);

            if (ModalOpen) DrawModal(panel);
            else
            {
                switch (_page)
                {
                    case Page.Hub: DrawHub(panel, e); break;
                    case Page.Mods: DrawMods(panel, e); break;
                    case Page.Settings: DrawSettings(panel, e); break;
                    case Page.Install: DrawInstall(panel, e); break;
                }
            }
            DrawFooter(panel);
            DrawToast();
            _g.EndPass(e);

            // swallow input so nothing below the overlay sees it
            if (e.type == EventType.KeyDown || e.type == EventType.MouseDown || e.type == EventType.ScrollWheel) e.Use();
        }
        catch (Exception ex) { LogOnce("OnGUI: " + ex); }
        finally { try { GUI.matrix = Matrix4x4.identity; GUI.color = Color.white; GUI.enabled = true; } catch { } }
    }

    void LogOnce(string msg)
    {
        if (msg == _lastError) return;
        _lastError = msg;
        Plugin.L.LogError(msg);
    }

    void DrawFooter(Rect panel)
    {
        var r = new Rect(panel.x + 20, panel.yMax - 34, panel.width - 40, 28);
        _g.Text(r, $"{ManagerInfo.DisplayName} {ManagerInfo.Version}     Arrows / d-pad: move   Enter / A: select   Esc / B: back   {Plugin.Hotkey.Value}: close", _g.Small);
    }

    /// <summary>Toasts show even when the overlay is closed (e.g. after choosing a tool from the native menu).</summary>
    void DrawToastOnly(Event e)
    {
        if (_visible || _toast == null || Now > _toastUntil) return;
        _g.EnsureStyles();
        float s = Math.Max(0.4f, Screen.height / 1080f);
        GUI.matrix = Matrix4x4.Scale(new Vector3(s, s, 1));
        DrawToastAt(Screen.width / s);
        GUI.matrix = Matrix4x4.identity;
    }

    void DrawToast()
    {
        if (_toast == null || Now > _toastUntil) return;
        DrawToastAt(_g.W);
    }

    void DrawToastAt(float w)
    {
        var r = new Rect(w / 2 - 520, 8, 1040, 38);
        _g.Fill(r, new Color(0, 0, 0, 0.9f));
        _g.Frame(r, Info, 1);
        _g.Text(r, _toast, _g.Center);
    }

    void DrawModal(Rect panel)
    {
        var r = new Rect(panel.center.x - 450, panel.center.y - 170, 900, 340);
        _g.Fill(r, new Color(0.12f, 0.12f, 0.16f, 1f));
        _g.Frame(r, Warn, 2);
        _g.Text(new Rect(r.x + 30, r.y + 25, r.width - 60, 220), _modalText, _g.Wrap);
        float bw = Math.Min(260, (r.width - 60 - (_modalButtons.Count - 1) * 12) / _modalButtons.Count);
        float x = r.x + 30;
        foreach (var (label, act) in _modalButtons.ToArray())
        {
            if (_g.Button(new Rect(x, r.yMax - 70, bw, 44), label))
            {
                _modalText = null;
                _g.ResetFocus();
                try { act?.Invoke(); } catch (Exception ex) { Plugin.L.LogError(ex.ToString()); Toast("Error: " + ex.Message); }
                return;
            }
            x += bw + 12;
        }
    }

    // ------------------------------------------------------------------ hub

    float _hubScroll;

    void DrawHub(Rect panel, Event e)
    {
        float x = panel.x + 30, y = panel.y + 25, w = panel.width - 60;
        _g.Text(new Rect(x, y, w, 40), Plugin.NativeMenuTitle.Value, _g.Title);
        float closeY = y;
        y += 60;
        var entries = ModHub.Entries();
        var view = new Rect(x, y, w, panel.yMax - 60 - y);
        const float rowH = 96;
        if (e.type == EventType.ScrollWheel && view.Contains(e.mousePosition)) _hubScroll += e.delta.y * 30;
        int clip = _g.BeginClip(view);
        float ry = y - _hubScroll;
        foreach (var en in entries)
        {
            bool ok = en.Available(out var why);
            var r = new Rect(x, ry, w, rowH - 12);
            if (_g.Button(new Rect(r.x, r.y, 420, r.height), en.Title, enabled: ok))
            {
                Hide();
                ModHub.Launch(en);
                return;
            }
            _g.Text(new Rect(r.x + 440, r.y + 6, r.width - 450, 40), en.Description, _g.Wrap);
            if (!ok) _g.Text(new Rect(r.x + 440, r.y + 50, r.width - 450, 28), "Unavailable: " + why, _g.Small, Warn);
            ry += rowH;
        }
        _g.EndClip();
        _g.ScrollToFocus(clip, view, ref _hubScroll, entries.Count * rowH);
        if (_g.Button(new Rect(panel.xMax - 190, closeY, 160, 40), "Close")) Hide();
    }
}
