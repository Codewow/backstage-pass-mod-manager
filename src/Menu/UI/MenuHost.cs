using System;
using UnityEngine;

namespace BackstagePass.ModManager.UI;

/// <summary>
/// Minimal IL2CPP-injected MonoBehaviour. All logic lives in the plain C# <see cref="ManagerUi"/>, so the injected
/// type only exposes Unity messages.
/// </summary>
public class MenuHost : MonoBehaviour
{
    public MenuHost(IntPtr ptr) : base(ptr) { }

    void Awake()
    {
        ManagerUi.Instance ??= new ManagerUi();
        try { useGUILayout = false; } catch { }
    }

    void Update()
    {
        MainThread.Drain();
        Game.NativeMenu.Update();
        ManagerUi.Instance?.Update();
    }

    void OnGUI() => ManagerUi.Instance?.OnGUI();
}
