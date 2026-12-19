using System;

namespace HelloBackstage;

/// <summary>Adds an entry to the "Backstage" menu when the mod manager is installed. No compile-time reference needed.</summary>
static class HubRegistration
{
    public static void TryRegister()
    {
        try
        {
            // Direct lookup by assembly-qualified name (scanning every assembly logs noisy load warnings).
            var hub = Type.GetType("BackstagePass.ModManager.ModHub, BackstagePass.ModManager", false);
            if (hub == null) return;
            var register = hub.GetMethod("Register", new[]
            {
                typeof(string), typeof(string), typeof(string), typeof(Action), typeof(Func<bool>), typeof(Func<string>),
            });
            register?.Invoke(null, new object[]
            {
                Plugin.Guid, "Hello Backstage", "The example mod's window.",
                (Action)(() => HelloHost.Visible = true),       // called on the main thread
                (Func<bool>)(() => true),                       // available? (e.g. "only during a song")
                (Func<string>)(() => null),                     // reason shown when unavailable
            });
        }
        catch (Exception e) { Plugin.L.LogWarning("Backstage menu registration failed: " + e.Message); }
    }
}
