using System;
using BackstagePass.ModManager.Core;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using HarmonyLib;
using Il2CppInterop.Runtime.Injection;
using UnityEngine;

namespace BackstagePass.ModManager;

[BepInPlugin(ManagerInfo.PluginGuid, ManagerInfo.DisplayName, ManagerInfo.Version)]
public class Plugin : BasePlugin
{
    internal static ManualLogSource L;
    internal static Plugin Instance;

    internal static ConfigEntry<string> Hotkey;
    internal static ConfigEntry<float> UiScale;
    internal static ConfigEntry<bool> NativeMenuEntry;
    internal static ConfigEntry<string> NativeMenuTitle;
    internal static ConfigEntry<bool> BlockGameInput;
    internal static ConfigEntry<bool> BlockGameMouse;
    internal static ConfigEntry<long> SteamAppId;

    internal static ModLayout Layout;

    public override void Load()
    {
        L = Log;
        Instance = this;
        Hotkey = Config.Bind("General", "Hotkey", "F10", "Key (UnityEngine.InputSystem.Key name) that opens/closes the mod manager overlay.");
        UiScale = Config.Bind("General", "UiScale", 1f, new ConfigDescription("Overlay size multiplier.", new AcceptableValueRange<float>(0.5f, 2.5f)));
        NativeMenuEntry = Config.Bind("MainMenu", "NativeEntry", true,
            "Add a 'Backstage' entry to the game's main menu that opens a submenu with the mod tools. Turn off if it misbehaves (F10 always works).");
        NativeMenuTitle = Config.Bind("MainMenu", "Title", "Backstage", "Label of the main-menu entry.");
        BlockGameInput = Config.Bind("General", "BlockGameInput", true, "Keep the game's menus from reacting to keys/controller while the overlay is open.");
        BlockGameMouse = Config.Bind("General", "BlockGameMouse", true, "Disable the game's UI mouse input (EventSystem) while the overlay is open.");
        SteamAppId = Config.Bind("Restart", "SteamAppId", 4452700L, "Steam app id used by 'Restart game' (steam://rungameid/<id>).");

        try
        {
            Layout = new ModLayout(Paths.GameRootPath);
            ModHub.Register(ModHub.BuiltInManagerId, "Mod Manager", "Installed mods: enable, disable, settings, updates, install from Downloads.",
                () => UI.ManagerUi.Instance?.OpenManager());

            var h = new Harmony(ManagerInfo.PluginGuid);
            Game.InputBlock.Apply(h);
            if (NativeMenuEntry.Value) Game.NativeMenu.Apply(h);

            ClassInjector.RegisterTypeInIl2Cpp<UI.MenuHost>();
            var go = new GameObject("BackstagePass.ModManager");
            UnityEngine.Object.DontDestroyOnLoad(go);
            go.hideFlags = HideFlags.HideAndDontSave;
            go.AddComponent<UI.MenuHost>();
            L.LogInfo($"{ManagerInfo.DisplayName} {ManagerInfo.Version} ready. Press {Hotkey.Value} for the mod menu.");
        }
        catch (Exception e) { L.LogError("Mod manager menu failed to start: " + e); }
    }
}
