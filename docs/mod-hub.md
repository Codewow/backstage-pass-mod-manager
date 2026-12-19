# ModHub: adding your tool to the "Backstage" menu

The mod manager adds a **Backstage** entry to the game's main menu (home screen list). Selecting it opens a
submenu, built from the game's own menu objects, that lists every registered tool plus **Mod Manager**.
It works with controller, keyboard and mouse like the game's own entries. Tools that are unavailable right now
(for example a venue tool outside a custom song) are shown locked, with the reason in their label.
The same list is the **Tools** page of the F10 overlay, which is the fallback whenever the native entry can't be
built.

## API

```csharp
namespace BackstagePass.ModManager;
public static class ModHub
{
    // open: runs on Unity's main thread after the menu has closed.
    // isAvailable: optional; when it returns false the entry is locked/greyed.
    public static void Register(string id, string title, string description, Action open, Func<bool> isAvailable = null);
    public static void Register(string id, string title, string description, Action open, Func<bool> isAvailable, Func<string> unavailableReason);
    public static bool Unregister(string id);
    public static bool IsRegistered(string id);
    public static void OpenHub();   // opens the Backstage list (native submenu on the main menu, else the overlay)
}
```

- `id`: your plugin GUID or mod id. Registering the same id again replaces the entry.
- Register from your plugin's `Load()` (the manager loads first if you add the soft dependency below, but
  registering later is fine too).
- Callbacks are wrapped: an exception in `open` or `isAvailable` is logged and shown as a toast, never thrown into
  the game.

## Copy-paste: register without a compile-time reference

```csharp
using System;
using HarmonyLib;

[BepInPlugin(Guid, "My Tool", "1.0.0")]
[BepInDependency("local.backstagepass.modmanager", BepInDependency.DependencyFlags.SoftDependency)]
public class Plugin : BasePlugin
{
    public override void Load()
    {
        // ... your normal setup, hotkey etc. ...
        RegisterWithModHub();
    }

    static void RegisterWithModHub()
    {
        try
        {
            var hub = AccessTools.TypeByName("BackstagePass.ModManager.ModHub");
            if (hub == null) return;   // mod manager not installed: keep only the hotkey
            var register = hub.GetMethod("Register", new[]
            {
                typeof(string), typeof(string), typeof(string), typeof(Action), typeof(Func<bool>), typeof(Func<string>),
            });
            register?.Invoke(null, new object[]
            {
                "local.backstagepass.charteditor",                 // id
                "Chart Editor",                                    // title (menu label)
                "Edit the notes of your custom songs.",            // description
                (Action)(() => MyOverlay.Open()),                  // open
                (Func<bool>)(() => true),                          // isAvailable
                (Func<string>)(() => null),                        // reason when unavailable
            });
        }
        catch (Exception e) { Log.LogWarning("ModHub registration failed (hotkey still works): " + e.Message); }
    }
}
```

A tool that only works in some situations:

```csharp
(Func<bool>)(() => GameBridge.SongId?.StartsWith("cs_") == true),
(Func<string>)(() => "start a custom song first"),
```

Planned registrations: Song Browser (song loader), Chart Editor, Venue Builder (available during a custom
song), World Tour. The manager registers **Mod Manager** itself.

## How the native entry is built (for debugging)

All hooks are in `src/Menu/Game/NativeMenu.cs` and take no struct/generic parameters:

| Hook | Purpose |
|---|---|
| postfix `RebirthClient.Menu.MainMenu.MainMenu.OnEnable()` | Clone the last button of `MainMenu._mainSubMenu` next to it (label via `LocalizeText.SetTextDirectly`, then the `LocalizeText` component is disabled). Clone `MainMenu._trainingSubMenu` as the Backstage submenu and empty it down to one inactive item template. |
| prefix `RebirthClient.Common.Menu.SubmittableNavigatable.Submit(Player)` | Presses on our clones (controller/keyboard via `NavGroup`, mouse via `OnPointerClick`) run our action; the original (with the template's persistent UnityEvents) is skipped. |
| prefix `MainMenu.SetActiveSubMenu(SubMenu, bool)` | While the Backstage submenu is open, any sub-menu switch (e.g. the cloned group's Back = `_onRed` → `Show*SubMenu`) closes it and goes to `ShowMainSubMenu()`. |
| prefix `MainMenu.OnDisable()` | Leaving the main menu resets `_currentSubMenu` to `Main`. |
| prefix `MainMenu.ShowPreview(CanvasGroup)` | Suppressed while our entries are selected (their cloned `_onSelected` would show the template's preview art). |

Opening the submenu: `MainMenu.SetActiveSubMenu(Training, force: true)`, hide `_trainingSubMenu`, show our clone
(CanvasGroup alpha 1), `NavGroup.SelectElement(0)`, `_subMenuTitle.SetTextDirectly("Backstage")`. Escape,
Backspace and gamepad B are also polled as a fallback "back". Any exception disables the native entry for the
session and logs `Main-menu entry disabled (...)`; F10 keeps working. Turn the native entry off with
`[MainMenu] NativeEntry = false` in `BepInEx\config\local.backstagepass.modmanager.cfg`.
