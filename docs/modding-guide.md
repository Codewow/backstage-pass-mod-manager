# Writing mods: guide, tips and examples

This guide is for people writing their own BepInEx plugins for the game and shipping them as Backstage mods.
A complete, buildable template lives in [`examples/HelloBackstage`](../examples/HelloBackstage). It covers:
- config entries;
- an IMGUI window;
- safe hooks;
- a Backstage menu entry.

Contents:
1. [Setup](#1-setup)
2. [Making your own decompiled reference](#2-making-your-own-decompiled-reference)
3. [Reading the reference](#3-reading-the-reference)
4. [Hooking with Harmony on IL2CPP](#4-hooking-with-harmony-on-il2cpp)
5. [IL2CPP gotchas](#5-il2cpp-gotchas-learned-the-hard-way)
6. [UI options](#6-ui-options)
7. [Useful places in the game](#7-useful-places-in-the-game)
8. [Rules for well-behaved mods](#8-rules-for-well-behaved-mods)
9. [Packaging, testing, debugging](#9-packaging-testing-debugging)

## 1. Setup

- **.NET 8 SDK.** Plugins target `net6.0`, which BepInEx 6 IL2CPP runs on.
- **The game with BepInEx 6 be.794 (IL2CPP).** The Backstage installer sets this up. Start the game once so that
  BepInEx generates `BepInEx\interop\*.dll`. These are managed wrappers for every game and Unity type, and they
  are what you compile against.
- **Project file.** See `examples/HelloBackstage/src/HelloBackstage.csproj`:
  - reference `BepInEx\core\*.dll` and `BepInEx\interop\*.dll` with `Private="false"`;
  - keep `GameDir` in an untracked `local.props`;
  - never commit or ship anything from `interop` or the game folder.
- **Regenerating the interop.** After a game update BepInEx rebuilds it automatically on the next start. Rebuild
  your mod against the new interop, then check your hooks still resolve (see section 9).

## 2. Making your own decompiled reference

The interop DLLs give you **signatures only**: every method body is a stub that calls into native code. To learn
*what a method does*, generate a reference from your own copy of the game with
[Cpp2IL](https://github.com/SamboyCoding/Cpp2IL):

```
Cpp2IL --game-path "<game folder>" --output-as diffable-cs --output-to <somewhere outside the game folder>\cs
Cpp2IL --game-path "<game folder>" --output-as isil        --output-to <somewhere>\isil
```

- **diffable-cs** gives one C# file per type: fields **with offsets**, method signatures, attributes, and the
  constant values of enums and consts. It's fast to grep, and the best map of the code base.
- **isil** gives Cpp2IL's instruction-level dump of method bodies. It's slow to read, but it's the only way to see
  *what* a method does. That covers:
  - which methods it calls, in what order;
  - which fields it reads;
  - which constants it uses (layout numbers, thresholds, flag bits).
- Re-run both after every game update and diff the C# output to see what changed.
- **Keep the output private.** It's derived from the game's code, so never commit it, paste it into issues or put
  it in a mod. Share findings (type names, what a method does, offsets) in your own words.

## 3. Reading the reference

- **Start from what you can see.**
  - Grep for a menu name, setting or UI label.
  - Grep for a field type, such as `CanvasGroup _xyzSubMenu`.
  - Grep for an enum value.
  - Class names are descriptive: `MainMenu`, `SettingsMenu`, `GameplayManager`, `PlayerPanel`, ...
- **Follow the data.** Find the field that holds what you want, then grep the ISIL for its offset (for example
  `+0x68`) to find every method that reads or writes it.
- **Who calls what.** Grep the ISIL for a method name to find its callers. Unity messages (`Awake`, `OnEnable`,
  `Update`, `OnDestroy`) and UI callbacks (`<OnInitialize>b__3_0`, i.e. lambdas) are common entry points.
- **Compiler-generated names:**
  - `<Method>b__N_M` is a lambda.
  - `<Method>d__N` is an iterator or async state machine.
  - `<>c` holds static lambdas.
  - Async methods that return `UniTask` are split across these, so hook the code they call rather than the async
    method itself (see section 5).
- **Inlining.** Small methods can be inlined into their callers by the IL2CPP compiler. If your hook never fires,
  look in the ISIL for a `call` to it. If there's none, hook the caller instead.

## 4. Hooking with Harmony on IL2CPP

The template's `Hooks.cs` shows the pattern:

```csharp
var target = AccessTools.Method(typeof(RebirthClient.Menu.MainMenu.MainMenu), "OnEnable");
harmony.Patch(target, postfix: new HarmonyMethod(typeof(Hooks), nameof(MainMenuOnEnable)));

static void MainMenuOnEnable(Il2CppObjectBase __instance)
{
    try { var menu = __instance.Cast<RebirthClient.Menu.MainMenu.MainMenu>(); /* ... */ }
    catch (Exception e) { Plugin.L.LogError(e); }
}
```

- **One `Patch` call per hook**, each in its own try/catch. Log and skip a missing or failed target instead of
  aborting the plugin.
- **Decide what to do if a required hook fails.** If your feature is unsafe without it, for example a guard that
  keeps something offline, disable the feature completely.
- **Parameters:** use `__instance`, `__result` (with `ref` to change it), and parameters by their exact names.
  `__state` passes data from a prefix to a postfix.
- **Prefixes:** a prefix returning `bool` can skip the original by returning `false`. Do that only when you fully
  replace the original's behaviour.
- **Private fields:** the interop exposes them as properties with the same name (`menu._mainSubMenu`). Prefer them
  over raw offsets.
- **Statics** work the same way: `GlobalVariables.Songs`, ...
- **Calling game methods:** call the interop method directly. To reach a private method, use
  `AccessTools.Method(...)`, then `.Invoke`.

## 5. IL2CPP gotchas (learned the hard way)

- **No `object[] __args`** in patches. Name the parameters.
- **Don't hook generic methods on value types.** That includes methods returning or taking `UniTask<T>`,
  `NativeList<T>`, `Span<T>`, and similar. The patch may silently never run, or crash. Hook a non-generic caller
  or callee instead.
- **Methods taking or returning structs by value work.** Declare the parameter with the interop struct type, and
  be careful.
- **Inlined methods** never hit your hook (see section 3). Verify with a log line the first time.
- **Injected `MonoBehaviour`s:**
  - call `ClassInjector.RegisterTypeInIl2Cpp<T>()` before `AddComponent<T>()`;
  - give them a `(IntPtr ptr) : base(ptr)` constructor;
  - expose only Unity messages. Keep logic in a plain C# class, because members with managed-only types (lists,
    delegates) can break injection.
- **Interop collections:**
  - `Il2CppSystem.Collections.Generic.List<T>` is not `System.Collections.Generic.List<T>`; iterate with
    `for (i < Count)`.
  - `Il2CppStructArray<T>` and `Il2CppReferenceArray<T>` wrap native arrays.
  - Strings convert implicitly.
- **Casting:** `obj.Cast<T>()` throws if the type is wrong. `obj.TryCast<T>()` returns null instead.
- **Stripped engine methods.** Some Unity methods are stripped from the managed wrappers, for example
  `Camera.set_projectionMatrix` and `Display.Activate`. They still exist natively: resolve them with
  `IL2CPP.ResolveICall<TDelegate>("UnityEngine.Camera::set_projectionMatrix_Injected")` and pass the native
  pointer.
- **Threading:** Unity objects may only be touched on the main thread. Marshal results back from `Task`s and
  `HttpClient` callbacks, for example with a queue drained in `Update`.
- **Input:** the game uses the **new Input System**, so `UnityEngine.Input.GetKeyDown` may do nothing. Either:
  - use `UnityEngine.InputSystem.Keyboard.current[Key.F11].wasPressedThisFrame`, or
  - read IMGUI key events in `OnGUI`.

  The same key press can reach both, so debounce toggles.
- **Exceptions in `OnGUI` and `Update` repeat every frame** and flood the log. Catch them, log once, and close or
  disable.
- **HarmonyX `AccessTools.TypeByName`** scans every assembly and logs scary but harmless type-load warnings. When you
  know the assembly, use `Type.GetType("Namespace.Type, AssemblyName")` instead.

## 6. UI options

| Option | Look | Effort | Notes |
|---|---|---|---|
| **IMGUI** (`OnGUI`, `GUI.*`) | Plain | Lowest | The most robust from a mod, and what the Backstage tools use. Scale with `GUI.matrix` by `Screen.height / 1080`. Block the game's input while open. |
| **Clone the game's uGUI** | Native | Medium to high | The game's menus are uGUI with TextMeshPro text. Clone existing buttons, rows or panels and re-label them (see below). This is how the Backstage main-menu entry works. |
| **UI Toolkit** (`UIDocument`) | Custom | Medium | The engine module ships with the game, but the game's menus don't use it. You'd have to style everything yourself. |

Notes on cloning native UI (from `src/Menu/Game/NativeMenu.cs`):
- **Clone templates while they're inactive**, so `Awake` and `OnEnable` don't run before you've reconfigured them.
- **Labels** use the game's `LocalizeText`. Call `SetTextDirectly(text)`, then **disable** that component, or its
  `Start()` puts the template's text back.
- **Navigation:** after adding or removing elements, call `SetHierarchyDirty()` on the parent `HierarchicalNavGroup`
  so keyboard and controller navigation pick them up.
- **Fades:** the game fades whole menus via `CanvasGroup` tweens. When you swap menus yourself, force the other
  group's `alpha`, `interactable` and `blocksRaycasts`, or it can stay visible underneath.
- **Presses:** intercept them with a prefix on the button's `Submit`, matched by the object's `Pointer`.
- **Failure handling:** when anything fails, remove what you added and fall back to your hotkey.

## 7. Useful places in the game

These are starting points found while building the Backstage mods. Names are as they appear in the interop
assemblies; check them against your own reference after updates.

- **Menus:**
  - `RebirthClient.Menu.MainMenu.MainMenu`: Home Screen lists (`_mainSubMenu`, `_trainingSubMenu`, ...),
    `SetActiveSubMenu`, `ShowMainSubMenu`, `ShowPreview`.
  - `SettingsMenu`: settings tabs (general, audio, graphics), built from `ToggleField`, `SliderField` and
    `CarouselField` rows.
  - Per-player panels: `PlayerPanel`, `PanelMenu`, `AdvancedSettingsPanelMenu`, `ModifierPanelMenu`.
- **Songs:**
  - `GlobalVariables.Songs.Cache.SongsByID` is the song list the menus use.
  - A song is launched by building `GameplayParameters`, then
    `LoadingRoutineHelpers.EnqueueGameplayScene` + `LoadingManager.UnloadSceneAndLoad`.
- **Gameplay:**
  - `GameplayManager` handles player spawning, `PositionTracks()` (highway layout, every frame) and the finish flow.
  - `Band.CreateResultStats` produces results.
  - Per-player modifiers are `NoteModifier` flags, read through `GameplayManager.GetInstrumentSelection(Player)`.
- **Highways:** each highway has its own `Camera`, and they all render into one shared RenderTexture shown over the
  venue. `HighwayCamera` holds fade and draw distance.
- **Profiles and cosmetics:**
  - `Profile.Persona.get_Character()` is the character used on stage.
  - `Cosmetic.IsAvailable()` tells you whether the player owns something. It's read-only and local.
- **Progression and online:**
  - `ProgressionTracker.UpdateSongStats`, `AchievementManager.ApplyResultStats` and
    `GameplayManager.SaveReplayAndStats` update progress.
  - Analytics, replays and leaderboards go through `HttpClient.SendAsync` and `SendAsyncWorker`.
  - The rules in the next section apply here.

## 8. Rules for well-behaved mods

These are the rules the Backstage mods follow. Please follow them too:
- **Don't touch DRM or licensed content.** Never decrypt, extract or redistribute the game's packaged songs, audio
  or art. Mods add **the player's own** content.
- **Keep custom and modded play offline.**
  - Don't let custom songs or modified charts reach leaderboards, replays, stats uploads or online rooms.
  - If your mod changes gameplay, gate online requests while it's active.
  - If the gate can't be installed, disable your feature.
- **Don't edit the player's real progress.** That means XP, currencies, unlocks, cosmetics and achievements. Keep
  your own data in your own file under `BepInEx\config\<your mod>\`. Write it atomically and keep a backup.
- **Don't grant paid or locked items.** Only offer what `Cosmetic.IsAvailable()` says the player owns.
- **Fail closed and quietly.** Catch everything at hook boundaries, and log once instead of every frame. Disable your
  mod rather than leave the game half-patched.
- **Use visual-only hooks for visual features.** Don't change timing, scoring, input or network when you don't need
  to, and say so in your README.
- **Respect the player's settings.** Don't overwrite the game's saved settings or profile. Read them, and override at
  runtime only while your feature is active.
- **Use the game's name sparingly in your repo and package names.** Call it "the game" where you can; trademarks
  belong to their owners.

## 9. Packaging, testing, debugging

- **Manifest:** see [mod-format.md](mod-format.md) (`backstage-mod.json`). Package with
  `tools\pack-mod.ps1 -Manifest backstage-mod.json -Plugin <dll> -Out dist`.
- **Install for testing:** drop the zip into `<game>\Mods\` and start the game. The manager installs it into
  `BepInEx\plugins\<id>\`. Plugin DLLs are locked while the game runs, so restart to apply changes.
- **Logs:**
  - `BepInEx\LogOutput.log` holds everything from the last start.
  - Log a clear "ready" line from `Load()`, and one line the first time each hook fires.
  - Watch the log live with `Get-Content LogOutput.log -Wait`.
- **Offline tests:** keep logic that doesn't touch Unity (parsers, layout math, generators) in plain classes, and
  test them with a small console project (see `tests\ModManagerTests`). They run in seconds, without the game.
- **After a game update:**
  1. Start once so BepInEx regenerates the interop.
  2. Rebuild.
  3. Watch for "hook target not found" lines.
  4. Re-run Cpp2IL and diff the C# output for the types you hook.
- **Backstage menu:** register with `ModHub.Register` (see [mod-hub.md](mod-hub.md), and the template's
  `HubRegistration.cs`). It's optional; your hotkey should always work without the manager.
