using System;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using HarmonyLib;
using Il2CppInterop.Runtime.Injection;
using UnityEngine;

namespace HelloBackstage;

// Soft dependency: load after the mod manager when it is installed, but work without it.
[BepInDependency("local.backstagepass.modmanager", BepInDependency.DependencyFlags.SoftDependency)]
[BepInPlugin(Guid, "Hello Backstage", "0.1.0")]
public class Plugin : BasePlugin
{
    public const string Guid = "example.hellobackstage";   // also the config file name: BepInEx\config\<Guid>.cfg
    internal static ManualLogSource L;
    internal static ConfigEntry<KeyCode> Hotkey;
    internal static ConfigEntry<string> Greeting;

    public override void Load()
    {
        L = Log;
        // Config entries show up in the mod manager's Settings page automatically.
        Hotkey = Config.Bind("General", "Hotkey", KeyCode.F11, "Key that shows/hides the example window.");
        Greeting = Config.Bind("General", "Greeting", "Hello from Backstage!", "Text shown in the window.");

        // 1. A MonoBehaviour for Update/OnGUI. IL2CPP needs managed types registered before AddComponent.
        ClassInjector.RegisterTypeInIl2Cpp<HelloHost>();
        var go = new GameObject("HelloBackstageHost");
        UnityEngine.Object.DontDestroyOnLoad(go);
        go.hideFlags = HideFlags.HideAndDontSave;
        go.AddComponent<HelloHost>();

        // 2. Hooks. Each one is installed separately so one failure doesn't take the others down.
        Hooks.Apply(new Harmony(Guid));

        // 3. Optional entry in the Backstage menu.
        HubRegistration.TryRegister();

        L.LogInfo($"Hello Backstage loaded. Press {Hotkey.Value}.");
    }
}
