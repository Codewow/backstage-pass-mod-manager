using System;
using System.Diagnostics;
using UnityEngine;

namespace BackstagePass.ModManager.Game;

/// <summary>Restarts the game through Steam: a hidden helper waits for this process to exit, then opens steam://rungameid/&lt;id&gt;.</summary>
internal static class Restart
{
    public static bool Now(out string error)
    {
        error = null;
        try
        {
            int pid = Environment.ProcessId;
            long app = Plugin.SteamAppId.Value;
            // Steam refuses to start a game that is still running, so the helper waits for our exit first.
            var cmd = $"$p = Get-Process -Id {pid} -ErrorAction SilentlyContinue; if ($p) {{ $p.WaitForExit(60000) | Out-Null }}; Start-Sleep -Seconds 2; Start-Process 'steam://rungameid/{app}'";
            var psi = new ProcessStartInfo("powershell.exe")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden,
            };
            foreach (var a in new[] { "-NoProfile", "-ExecutionPolicy", "Bypass", "-WindowStyle", "Hidden", "-Command", cmd }) psi.ArgumentList.Add(a);
            using (Process.Start(psi)) { }
            Plugin.L.LogInfo($"Restarting through Steam (app {app})");
        }
        catch (Exception e)
        {
            error = "could not start the restart helper: " + e.Message;
            Plugin.L.LogError(error);
            return false;
        }
        try { Application.Quit(); }
        catch (Exception e) { error = "Application.Quit failed: " + e.Message; Plugin.L.LogError(error); return false; }
        return true;
    }
}
