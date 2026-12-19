using System;
using UnityEngine;

namespace BackstagePass.ModManager.UI;

/// <summary>
/// IMGUI helpers that only use what this game build keeps: GUI.Label/Button/TextField/DrawTexture, GUI.color,
/// GUI.enabled, GUI.matrix and GUIStyle (no GUILayout, sliders, toggles, toolbars or scroll views).
/// Adds keyboard/controller focus navigation: every <see cref="Button"/> is a focus stop; Up/Down/Left/Right move
/// the focus, Confirm presses the focused button.
/// </summary>
internal sealed class Gui
{
    Texture2D _white;
    public GUIStyle Label, Small, Bold, Header, Title, Wrap, Center, Right, Field;
    public float W = 1920, H = 1080;

    // focus navigation
    int _count, _lastCount, _focus;
    bool _activate;
    int _pendingMove;
    bool _pendingConfirm;
    public Rect FocusRect { get; private set; }
    public bool FocusDrawn { get; private set; }
    int _clipId, _focusClip;

    /// <summary>Rect outside which controls are not drawn (lists); null = everything.</summary>
    public Rect? Clip;

    public Texture2D White
    {
        get
        {
            if (_white == null || !_white)
            {
                _white = new Texture2D(1, 1, TextureFormat.RGBA32, false);
                _white.SetPixel(0, 0, Color.white);
                _white.Apply();
                _white.hideFlags = HideFlags.HideAndDontSave;
                Label = null;
            }
            return _white;
        }
    }

    /// <summary>Call from OnGUI (GUI.skin is only valid there).</summary>
    public void EnsureStyles()
    {
        var _ = White;
        if (Label != null) return;
        Label = new GUIStyle(GUI.skin.label) { fontSize = 18, wordWrap = false, clipping = TextClipping.Clip, richText = false, alignment = TextAnchor.MiddleLeft };
        Label.normal.textColor = new Color(0.93f, 0.93f, 0.93f);
        Small = new GUIStyle(Label) { fontSize = 15 };
        Small.normal.textColor = new Color(0.72f, 0.74f, 0.78f);
        Bold = new GUIStyle(Label) { fontStyle = FontStyle.Bold };
        Header = new GUIStyle(Label) { fontSize = 22, fontStyle = FontStyle.Bold };
        Header.normal.textColor = new Color(1f, 0.82f, 0.4f);
        Title = new GUIStyle(Header) { fontSize = 30 };
        Wrap = new GUIStyle(Label) { wordWrap = true, alignment = TextAnchor.UpperLeft, fontSize = 16 };
        Center = new GUIStyle(Label) { alignment = TextAnchor.MiddleCenter };
        Right = new GUIStyle(Label) { alignment = TextAnchor.MiddleRight };
        Field = new GUIStyle(GUI.skin.textField) { fontSize = 17, alignment = TextAnchor.MiddleLeft };
    }

    // ------------------------------------------------------------------ focus

    public void Move(int delta) => _pendingMove += delta;
    public void Confirm() => _pendingConfirm = true;
    public void ResetFocus() { _focus = 0; _pendingMove = 0; _pendingConfirm = false; }

    /// <summary>Start of every OnGUI pass.</summary>
    public void BeginPass(Event e)
    {
        _count = 0;
        _clipId = 0;
        Clip = null;
        _activate = false;
        if (e.type == EventType.Repaint)
        {
            if (_pendingMove != 0 && _lastCount > 0)
                _focus = ((_focus + _pendingMove) % _lastCount + _lastCount) % _lastCount;
            _pendingMove = 0;
            _activate = _pendingConfirm;
            _pendingConfirm = false;
            FocusDrawn = false;
        }
    }

    /// <summary>End of every OnGUI pass.</summary>
    public void EndPass(Event e)
    {
        if (e.type != EventType.Repaint) return;
        _lastCount = _count;
        if (_count > 0 && _focus >= _count) _focus = _count - 1;
        _activate = false;
    }

    /// <summary>Marks the start of a clipped list; returns its id for <see cref="ScrollToFocus"/>.</summary>
    public int BeginClip(Rect r) { Clip = r; return ++_clipId; }
    public void EndClip() => Clip = null;

    /// <summary>Scrolls a list so the focused control (if it is in that list) is visible.</summary>
    public void ScrollToFocus(int clipId, Rect view, ref float scroll, float contentHeight)
    {
        if (_focusClip == clipId && FocusRectValid)
        {
            if (FocusRect.y < view.y) scroll -= view.y - FocusRect.y + 4;
            else if (FocusRect.yMax > view.yMax) scroll += FocusRect.yMax - view.yMax + 4;
        }
        scroll = Mathf.Clamp(scroll, 0, Mathf.Max(0, contentHeight - view.height));
    }

    bool FocusRectValid;

    bool Visible(Rect r) => Clip is not Rect c || (r.y >= c.y - 1 && r.yMax <= c.yMax + 1);

    // ------------------------------------------------------------------ drawing

    public void Fill(Rect r, Color c)
    {
        var old = GUI.color;
        GUI.color = c;
        GUI.DrawTexture(r, White);
        GUI.color = old;
    }

    public void Frame(Rect r, Color c, float t = 2f)
    {
        Fill(new Rect(r.x, r.y, r.width, t), c);
        Fill(new Rect(r.x, r.yMax - t, r.width, t), c);
        Fill(new Rect(r.x, r.y, t, r.height), c);
        Fill(new Rect(r.xMax - t, r.y, t, r.height), c);
    }

    public void Text(Rect r, string s, GUIStyle st = null, Color? color = null)
    {
        if (!Visible(r)) return;
        st ??= Label;
        if (color is Color c)
        {
            var old = st.normal.textColor;
            st.normal.textColor = c;
            GUI.Label(r, s ?? "", st);
            st.normal.textColor = old;
        }
        else GUI.Label(r, s ?? "", st);
    }

    /// <summary>A button that is also a keyboard/controller focus stop.</summary>
    public bool Button(Rect r, string text, bool on = false, bool enabled = true, Color? tint = null)
    {
        int id = _count++;
        bool focused = id == _focus;
        if (focused) { FocusRect = r; FocusRectValid = true; _focusClip = Clip.HasValue ? _clipId : 0; }
        if (!Visible(r)) return focused && _activate && enabled;
        var oldBg = GUI.backgroundColor; var oldEn = GUI.enabled;
        GUI.backgroundColor = tint ?? (on ? new Color(0.35f, 0.8f, 1f) : Color.white);
        if (!enabled) GUI.enabled = false;
        bool clicked = GUI.Button(r, text ?? "");
        GUI.backgroundColor = oldBg; GUI.enabled = oldEn;
        if (focused) { Frame(new Rect(r.x - 3, r.y - 3, r.width + 6, r.height + 6), new Color(1f, 0.85f, 0.3f), 3f); FocusDrawn = true; }
        if (clicked) _focus = id;
        return enabled && (clicked || (focused && _activate));
    }

    public string TextField(Rect r, string value, string name)
    {
        if (!Visible(r)) return value;
        GUI.SetNextControlName(name);
        return GUI.TextField(r, value ?? "", Field);
    }
}
