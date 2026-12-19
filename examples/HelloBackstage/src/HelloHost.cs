using System;
using UnityEngine;

namespace HelloBackstage;

/// <summary>
/// Injected MonoBehaviour. Keep it thin: only Unity messages, no managed-only signatures
/// (Il2CppInterop can't expose methods with List&lt;T&gt;, delegates etc. on injected types).
/// </summary>
public class HelloHost : MonoBehaviour
{
    public HelloHost(IntPtr ptr) : base(ptr) { }

    internal static bool Visible;
    static int _menuVisits;

    internal static void MainMenuShown() => _menuVisits++;

    void Update()
    {
        // The game uses the new Input System; legacy Input.GetKeyDown may not work. OnGUI key events always do.
    }

    void OnGUI()
    {
        var e = Event.current;
        if (e != null && e.type == EventType.KeyDown && e.keyCode == Plugin.Hotkey.Value) { Visible = !Visible; e.Use(); }
        if (!Visible) return;

        // IMGUI: simple and robust from a mod. Scale to the screen so it is readable at 4K.
        float s = Screen.height / 1080f;
        var old = GUI.matrix;
        GUI.matrix = Matrix4x4.Scale(new Vector3(s, s, 1));
        try
        {
            var r = new Rect(40, 40, 520, 200);
            GUI.Box(r, "Hello Backstage");
            GUI.Label(new Rect(r.x + 20, r.y + 40, r.width - 40, 30), Plugin.Greeting.Value);
            GUI.Label(new Rect(r.x + 20, r.y + 70, r.width - 40, 30), $"Main menu opened {_menuVisits} time(s) this session");
            if (GUI.Button(new Rect(r.x + 20, r.y + 130, 140, 40), "Close")) Visible = false;
        }
        catch (Exception ex) { Plugin.L.LogError("OnGUI: " + ex); Visible = false; }   // never let an exception repeat every frame
        finally { GUI.matrix = old; }
    }
}
