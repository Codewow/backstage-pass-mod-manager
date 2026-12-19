using System;
using System.Diagnostics;
using BepInEx;
using BepInEx.Logging;
using BepInEx.Preloader.Core.Patching;
using BackstagePass.ModManager.Core;

namespace BackstagePass.ModManager.Patcher;

/// <summary>
/// Preloader patcher: before any plugin loads, syncs &lt;game&gt;\Mods\ into BepInEx\plugins\&lt;mod id&gt;\.
/// It patches no assemblies. It must never stop the game from starting, so everything is caught and logged.
/// </summary>
[PatcherPluginInfo(Guid, ManagerInfo.DisplayName + " (sync)", ManagerInfo.Version)]
public sealed class ModSyncPatcher : BasePatcher
{
    public const string Guid = "local.backstagepass.modmanager.patcher";
    static bool _ran;

    public override void Initialize() => RunOnce("Initialize");

    // Fallback in case a BepInEx build skips Initialize for patchers without patch methods.
    public override void Finalizer() => RunOnce("Finalizer");

    void RunOnce(string phase)
    {
        if (_ran) return;
        _ran = true;
        ManualLogSource log = null;
        try
        {
            log = Log ?? Logger.CreateLogSource("ModManager");
            var sw = Stopwatch.StartNew();
            var layout = new ModLayout(Paths.GameRootPath);
            var res = SyncEngine.Run(layout, new SyncOptions { Phase = "startup" }, new LogAdapter(log));
            log.LogInfo(res.Unchanged
                ? $"Mod sync ({phase}): unchanged, {sw.ElapsedMilliseconds} ms"
                : $"Mod sync ({phase}): {res.FilesWritten} file(s) written, {res.FilesDeleted} removed, {sw.ElapsedMilliseconds} ms");
        }
        catch (Exception e)
        {
            try { (log ?? Logger.CreateLogSource("ModManager")).LogError("Mod sync crashed (the game starts anyway): " + e); } catch { }
        }
    }

    sealed class LogAdapter : ILog
    {
        readonly ManualLogSource _l;
        public LogAdapter(ManualLogSource l) { _l = l; }
        public void Info(string m) => _l.LogInfo(m);
        public void Warn(string m) => _l.LogWarning(m);
        public void Error(string m) => _l.LogError(m);
    }
}
