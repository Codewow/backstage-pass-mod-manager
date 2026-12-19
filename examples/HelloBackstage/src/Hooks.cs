using System;
using System.Reflection;
using HarmonyLib;
using Il2CppInterop.Runtime.InteropTypes;

namespace HelloBackstage;

/// <summary>
/// Example hooks. Find targets in your own decompiled reference (see docs/modding-guide.md), then hook the
/// interop wrapper type from BepInEx\interop with Harmony.
/// </summary>
static class Hooks
{
    public static void Apply(Harmony h)
    {
        // Typed: compile-time checked against the interop assembly.
        Patch(h, AccessTools.Method(typeof(RebirthClient.Menu.MainMenu.MainMenu), "OnEnable"), postfix: nameof(MainMenuOnEnable));

        // By name: survives the type moving assemblies, returns null (logged, skipped) if it disappears in an update.
        Patch(h, AccessTools.Method(AccessTools.TypeByName("RebirthClient.Menu.MainMenu.MainMenu"), "OnDisable"), prefix: nameof(MainMenuOnDisable));
    }

    static void Patch(Harmony h, MethodBase target, string prefix = null, string postfix = null)
    {
        if (target == null) { Plugin.L.LogWarning($"Hook target not found ({prefix ?? postfix}); skipped"); return; }
        try
        {
            h.Patch(target,
                prefix: prefix == null ? null : new HarmonyMethod(typeof(Hooks), prefix),
                postfix: postfix == null ? null : new HarmonyMethod(typeof(Hooks), postfix));
        }
        catch (Exception e) { Plugin.L.LogWarning($"Hooking {target.DeclaringType?.Name}.{target.Name} failed: {e.Message}"); }
    }

    // __instance is the interop wrapper; Il2CppObjectBase works for any type, Cast<T>() gets the real one.
    static void MainMenuOnEnable(Il2CppObjectBase __instance)
    {
        try { HelloHost.MainMenuShown(); }
        catch (Exception e) { Plugin.L.LogError(e); }   // an exception escaping a hook can break the game's method
    }

    // Prefixes returning void always let the original run. Return bool false only when you really replace it.
    static void MainMenuOnDisable() { }
}
