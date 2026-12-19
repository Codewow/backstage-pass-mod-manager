using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using Il2CppInterop.Runtime.InteropTypes;
using RebirthClient.Common.Localization;
using RebirthClient.Common.Menu;
using UnityEngine;
using MainMenuT = RebirthClient.Menu.MainMenu.MainMenu;

namespace BackstagePass.ModManager.Game;

/// <summary>
/// The "Backstage" entry on the game's main menu (home screen) and its submenu of tools, built from the game's own
/// objects so they look and navigate (keyboard, controller, mouse) like the game's entries.
///
/// How (all hooks take at most __instance / ref bool __result, no struct or generic parameters):
///  - postfix MainMenu.OnEnable: clone the last button of MainMenu._mainSubMenu next to it ("Backstage"), and clone
///    MainMenu._trainingSubMenu (a CanvasGroup + HierarchicalNavGroup of buttons) as the Backstage submenu.
///    Labels: LocalizeText.SetTextDirectly, then the LocalizeText component is disabled so its Start() can't re-localize.
///    New Navigatables register with their parent NavGroup by themselves (Navigatable.Awake/OnEnable).
///  - prefix SubmittableNavigatable.Submit(Player): presses on our clones (controller, keyboard and mouse all end up
///    here) are handled by us and the original (with the template's persistent UnityEvents) is skipped.
///  - open: MainMenu.SetActiveSubMenu(Training, force) to leave the main list the game's way (static _currentSubMenu =
///    Training), then hide the training group and show ours, NavGroup.SelectElement(0).
///  - back: the cloned NavGroup keeps the template's persistent _onRed (Show*SubMenu); prefix MainMenu.SetActiveSubMenu
///    closes our submenu and redirects to MainMenu.ShowMainSubMenu(). Escape / gamepad B are polled as a fallback.
///  - prefix MainMenu.ShowPreview: suppressed while our entries are selected (the clones' _onSelected events would
///    show the template's preview art).
/// Any exception disables the native entry for the session (the F10 overlay keeps working).
/// </summary>
internal static class NativeMenu
{
    public static bool Failed { get; private set; }
    public static bool SubmenuOpen => _subOpen;

    static MainMenuT _menu;
    static GameObject _button;           // the "Backstage" entry on the main list
    static GameObject _submenu;          // our CanvasGroup (clone of the training submenu)
    static GameObject _itemTemplate;     // inactive item template inside _submenu
    static readonly Dictionary<IntPtr, Action> Handlers = new();
    static readonly List<GameObject> Items = new();
    static IntPtr _buttonPtr;
    static bool _subOpen, _redirecting;
    static float _openedAt;

    public static void Apply(Harmony h)
    {
        try
        {
            var mm = typeof(MainMenuT);
            Patch(h, AccessTools.Method(mm, nameof(MainMenuT.OnEnable)), postfix: nameof(OnEnablePostfix));
            Patch(h, AccessTools.Method(mm, nameof(MainMenuT.OnDisable)), prefix: nameof(OnDisablePrefix));
            Patch(h, AccessTools.Method(mm, nameof(MainMenuT.SetActiveSubMenu)), prefix: nameof(SetActiveSubMenuPrefix));
            Patch(h, AccessTools.Method(mm, nameof(MainMenuT.ShowPreview)), prefix: nameof(ShowPreviewPrefix));
            Patch(h, AccessTools.Method(typeof(SubmittableNavigatable), nameof(SubmittableNavigatable.Submit)), prefix: nameof(SubmitPrefix));
            Plugin.L.LogInfo("Main-menu 'Backstage' entry hooks installed");
        }
        catch (Exception e) { Fail("installing main-menu hooks", e); }
    }

    static void Patch(Harmony h, System.Reflection.MethodBase m, string prefix = null, string postfix = null)
    {
        if (m == null) throw new MissingMethodException("main-menu hook target not found");
        h.Patch(m, prefix: prefix == null ? null : new HarmonyMethod(typeof(NativeMenu), prefix),
                   postfix: postfix == null ? null : new HarmonyMethod(typeof(NativeMenu), postfix));
    }

    static void Fail(string what, Exception e)
    {
        if (!Failed) Plugin.L.LogError($"Main-menu entry disabled ({what} failed); use {Plugin.Hotkey.Value} instead. {e}");
        Failed = true;
        _subOpen = false;
        try { if (_button != null) UnityEngine.Object.Destroy(_button); } catch { }
        try { if (_submenu != null) UnityEngine.Object.Destroy(_submenu); } catch { }
        _button = _submenu = _itemTemplate = null;
        Handlers.Clear(); Items.Clear();
        _buttonPtr = IntPtr.Zero;
    }

    // ------------------------------------------------------------------ hooks

    static void OnEnablePostfix(Il2CppObjectBase __instance)
    {
        if (Failed) return;
        try { Inject(__instance.Cast<MainMenuT>()); }
        catch (Exception e) { Fail("adding the main-menu entry", e); }
    }

    static void OnDisablePrefix()
    {
        try
        {
            if (_subOpen)
            {
                _subOpen = false;
                if (_submenu != null) _submenu.SetActive(false);
                MainMenuT._currentSubMenu = MainMenuT.SubMenu.Main;   // come back to the main list next time
            }
        }
        catch (Exception e) { Fail("leaving the main menu", e); }
    }

    static bool SetActiveSubMenuPrefix()
    {
        if (!_subOpen || _redirecting || Failed) return true;
        try
        {
            CloseSubmenu();
            return false;
        }
        catch (Exception e) { Fail("closing the Backstage submenu", e); return true; }
    }

    static bool ShowPreviewPrefix()
    {
        if (Failed) return true;
        try
        {
            if (_subOpen) return false;
            if (_buttonPtr != IntPtr.Zero && _button != null)
            {
                var nav = _button.GetComponent<Navigatable>();
                if (nav != null && nav.Selected) return false;
            }
        }
        catch { }
        return true;
    }

    static bool SubmitPrefix(Il2CppObjectBase __instance, ref bool __result)
    {
        if (Failed || __instance == null) return true;
        try
        {
            if (!Handlers.TryGetValue(__instance.Pointer, out var act)) return true;
            __result = true;
            MainThread.Post(() => { try { act(); } catch (Exception e) { Fail("handling a Backstage menu press", e); } });
            return false;
        }
        catch (Exception e) { Fail("handling a menu press", e); return true; }
    }

    // ------------------------------------------------------------------ building

    static void Inject(MainMenuT menu)
    {
        _menu = menu;
        if (_button != null && _submenu != null && _button.transform.parent != null) return;   // still alive
        Handlers.Clear(); Items.Clear();

        // 1. the "Backstage" entry: a clone of the last visible entry of the main list, inserted before it
        var main = menu._mainSubMenu;
        if (main == null) throw new InvalidOperationException("MainMenu._mainSubMenu is null");
        var buttons = main.GetComponentsInChildren<SubmittableNavigatable>(true).Where(b => b != null && b.gameObject.activeSelf).ToList();
        if (buttons.Count == 0) throw new InvalidOperationException("no buttons in the main list");
        var tpl = buttons[buttons.Count - 1];
        var parent = tpl.transform.parent;
        var existing = parent.Find("BackstagePassEntry");
        _button = existing != null ? existing.gameObject : UnityEngine.Object.Instantiate(tpl.gameObject, parent);
        _button.name = "BackstagePassEntry";
        _button.transform.SetSiblingIndex(tpl.transform.GetSiblingIndex());
        SetLabel(_button, Plugin.NativeMenuTitle.Value);
        var nav = _button.GetComponent<SubmittableNavigatable>();
        try { nav.SetLocked(false); } catch { }
        _buttonPtr = nav.Pointer;
        Handlers[_buttonPtr] = OpenSubmenu;
        RefreshHierarchy(_button);

        // 2. the submenu: a clone of the training submenu, emptied down to one inactive item template
        var training = menu._trainingSubMenu;
        if (training == null) throw new InvalidOperationException("MainMenu._trainingSubMenu is null");
        var subParent = training.transform.parent;
        var oldSub = subParent.Find("BackstagePassSubmenu");
        if (oldSub != null) UnityEngine.Object.Destroy(oldSub.gameObject);
        bool wasActive = training.gameObject.activeSelf;
        if (wasActive) training.gameObject.SetActive(false);   // clone inactive: no Awake/OnEnable until we are ready
        try { _submenu = UnityEngine.Object.Instantiate(training.gameObject, subParent); }
        finally { if (wasActive) training.gameObject.SetActive(true); }
        _submenu.name = "BackstagePassSubmenu";
        var items = _submenu.GetComponentsInChildren<SubmittableNavigatable>(true).ToList();
        if (items.Count == 0) throw new InvalidOperationException("no buttons in the training submenu");
        _itemTemplate = items[0].gameObject;
        _itemTemplate.SetActive(false);
        _itemTemplate.name = "BackstagePassItemTemplate";
        foreach (var it in items.Skip(1)) { it.gameObject.SetActive(false); UnityEngine.Object.Destroy(it.gameObject); }
        Plugin.L.LogInfo($"Main menu: added '{Plugin.NativeMenuTitle.Value}' entry (template '{tpl.name}', submenu from '{training.name}')");
    }

    /// <summary>Sets a cloned entry's text, bypassing localization.</summary>
    static void SetLabel(GameObject go, string text)
    {
        var loc = go.GetComponentInChildren<LocalizeText>(true);
        if (loc != null)
        {
            loc.SetTextDirectly(text);
            loc.enabled = false;   // its Start() would re-apply the template's localization key
        }
        else Plugin.L.LogWarning($"No LocalizeText under {go.name}; label not set");
    }

    static void RefreshHierarchy(GameObject child)
    {
        try
        {
            var g = child.GetComponentInParent<HierarchicalNavGroup>();
            g?.SetHierarchyDirty();
        }
        catch { }
    }

    // ------------------------------------------------------------------ submenu

    static void OpenSubmenu()
    {
        if (_menu == null || _submenu == null || _itemTemplate == null) { UI.ManagerUi.Instance?.OpenHub(forceOverlay: true); return; }

        // rebuild the items (availability can change between visits)
        foreach (var go in Items) { if (go != null) { Handlers.Remove(go.GetComponent<SubmittableNavigatable>()?.Pointer ?? IntPtr.Zero); go.SetActive(false); UnityEngine.Object.Destroy(go); } }
        Items.Clear();
        var parent = _itemTemplate.transform.parent;
        foreach (var e in ModHub.Entries())
        {
            var go = UnityEngine.Object.Instantiate(_itemTemplate, parent);
            go.name = "BackstagePassItem_" + e.Id;
            bool ok = e.Available(out var reason);
            SetLabel(go, e.Title);   // short label; locked (greyed) when unavailable, reason shown as a toast on press
            var nav = go.GetComponent<SubmittableNavigatable>();
            var entry = e;
            Handlers[nav.Pointer] = () =>
            {
                if (!entry.Available(out var why)) { UI.ManagerUi.Instance?.Toast($"{entry.Title}: {why}"); return; }
                CloseSubmenu();
                ModHub.Launch(entry);
            };
            go.SetActive(true);
            try { nav.SetLocked(!ok); } catch { }
            Items.Add(go);
        }

        // leave the main list the game's way, then swap the training group for ours
        _redirecting = true;
        try { _menu.SetActiveSubMenu(MainMenuT.SubMenu.Training, true); }
        finally { _redirecting = false; }
        try { _menu._trainingSubMenu.gameObject.SetActive(false); } catch { }
        try { foreach (var p in _menu._allPreviews) if (p != null) p.alpha = 0f; } catch { }

        _submenu.SetActive(true);
        var cg = _submenu.GetComponent<CanvasGroup>();
        if (cg != null) { cg.alpha = 1f; cg.interactable = true; cg.blocksRaycasts = true; }
        RefreshHierarchy(Items.FirstOrDefault() ?? _submenu);
        var group = _submenu.GetComponent<NavGroup>() ?? _submenu.GetComponentInChildren<NavGroup>(true);
        group?.SelectElement(0, true, (SelectionOrigin)3);
        try { _menu._subMenuTitle?.SetTextDirectly(Plugin.NativeMenuTitle.Value); } catch { }
        _subOpen = true;
        _openedAt = Time.unscaledTime;
        HideMainList();
    }

    /// <summary>The game's fade between lists can leave the main list drawn under ours: keep it hidden while we are open.</summary>
    static void HideMainList()
    {
        try
        {
            var main = _menu?._mainSubMenu;
            if (main == null) return;
            if (main.alpha != 0f) main.alpha = 0f;
            main.interactable = false; main.blocksRaycasts = false;
        }
        catch { }
    }

    /// <summary>Closes our submenu and shows the game's main list.</summary>
    public static void CloseSubmenu()
    {
        if (!_subOpen) return;
        _subOpen = false;
        try { if (_submenu != null) _submenu.SetActive(false); } catch { }
        if (_menu == null) return;
        try { var main = _menu._mainSubMenu; if (main != null) { main.alpha = 1f; main.interactable = true; main.blocksRaycasts = true; } } catch { }
        _redirecting = true;
        try { _menu.ShowMainSubMenu(); }
        finally { _redirecting = false; }
    }

    /// <summary>Fallback "back" for when the template's persistent back action does nothing (called every frame).</summary>
    public static void Update()
    {
        if (!_subOpen || Failed) return;
        try
        {
            HideMainList();
            if (Time.unscaledTime - _openedAt < 0.2f) return;
            var kb = UnityEngine.InputSystem.Keyboard.current;
            var gp = UnityEngine.InputSystem.Gamepad.current;
            bool back = (kb != null && (kb.escapeKey.wasPressedThisFrame || kb.backspaceKey.wasPressedThisFrame)) ||
                        (gp != null && gp.buttonEast.wasPressedThisFrame);
            if (back) MainThread.Post(CloseSubmenu);   // after the game's own handling this frame
            if (_submenu == null || !_submenu.activeInHierarchy) _subOpen = false;
        }
        catch (Exception e) { Fail("polling back", e); }
    }

    /// <summary>True while the main menu with our entry is on screen.</summary>
    public static bool MainMenuVisible
    {
        get
        {
            try { return !Failed && _menu != null && _menu.isActiveAndEnabled; }
            catch { return false; }
        }
    }

    public static void OpenFromCode()
    {
        if (MainMenuVisible && !_subOpen) OpenSubmenu();
    }
}
