using System;
using System.Collections.Generic;
using System.Linq;

namespace BackstagePass.ModManager;

/// <summary>
/// The "Backstage" tool list (main-menu category, and the F10 overlay). Other mods add their tools here.
/// Designed to be called through reflection so mods need no compile-time reference; see docs/mod-hub.md.
/// All methods are safe to call from any thread and at any time after the manager plugin has loaded.
/// </summary>
public static class ModHub
{
    public sealed class Entry
    {
        public string Id { get; internal set; }
        public string Title { get; internal set; }
        public string Description { get; internal set; }
        internal Action Open;
        internal Func<bool> IsAvailable;
        internal Func<string> UnavailableReason;
        internal int Order;

        /// <summary>True unless the tool's availability check says otherwise (exceptions count as unavailable).</summary>
        public bool Available(out string reason)
        {
            reason = null;
            if (IsAvailable == null) return true;
            try
            {
                if (IsAvailable()) return true;
                try { reason = UnavailableReason?.Invoke(); } catch { }
                reason ??= "not available right now";
                return false;
            }
            catch (Exception e) { reason = "error: " + e.Message; return false; }
        }
    }

    static readonly object Gate = new();
    static readonly List<Entry> List = new();
    static int _order;

    /// <summary>Raised (on the caller's thread) when the list changes.</summary>
    public static event Action Changed;

    /// <summary>
    /// Adds (or replaces, by <paramref name="id"/>) a tool. <paramref name="open"/> runs on Unity's main thread after
    /// the menu has closed. <paramref name="isAvailable"/> (optional) greys the entry out when it returns false.
    /// </summary>
    public static void Register(string id, string title, string description, Action open, Func<bool> isAvailable = null) =>
        Register(id, title, description, open, isAvailable, null);

    /// <summary>As <see cref="Register(string,string,string,Action,Func{bool})"/>, with a text explaining why the tool is unavailable.</summary>
    public static void Register(string id, string title, string description, Action open, Func<bool> isAvailable, Func<string> unavailableReason)
    {
        if (string.IsNullOrWhiteSpace(id)) throw new ArgumentException("id is required", nameof(id));
        if (open == null) throw new ArgumentNullException(nameof(open));
        lock (Gate)
        {
            var e = List.FirstOrDefault(x => string.Equals(x.Id, id, StringComparison.OrdinalIgnoreCase));
            if (e == null) { e = new Entry { Id = id, Order = _order++ }; List.Add(e); }
            e.Title = string.IsNullOrWhiteSpace(title) ? id : title;
            e.Description = description ?? "";
            e.Open = open;
            e.IsAvailable = isAvailable;
            e.UnavailableReason = unavailableReason;
        }
        Plugin.L?.LogInfo($"ModHub: registered '{id}' ({title})");
        try { Changed?.Invoke(); } catch { }
    }

    public static bool Unregister(string id)
    {
        bool removed;
        lock (Gate) removed = List.RemoveAll(x => string.Equals(x.Id, id, StringComparison.OrdinalIgnoreCase)) > 0;
        if (removed) try { Changed?.Invoke(); } catch { }
        return removed;
    }

    public static bool IsRegistered(string id)
    {
        lock (Gate) return List.Any(x => string.Equals(x.Id, id, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Opens the Backstage tool list (native submenu if the main menu is showing, else the overlay).</summary>
    public static void OpenHub() => MainThread.Post(() => UI.ManagerUi.Instance?.OpenHub());

    /// <summary>Snapshot of the registered tools, in a stable order (the manager's own entry last).</summary>
    public static List<Entry> Entries()
    {
        lock (Gate) return List.OrderBy(e => e.Id == BuiltInManagerId ? 1 : 0).ThenBy(e => e.Order).ToList();
    }

    internal const string BuiltInManagerId = "backstagepass.modmanager";

    /// <summary>Runs a tool: on the main thread, logging instead of throwing.</summary>
    internal static void Launch(Entry e)
    {
        MainThread.Post(() =>
        {
            try { e.Open(); }
            catch (Exception ex) { Plugin.L.LogError($"ModHub: opening '{e.Id}' failed: {ex}"); UI.ManagerUi.Instance?.Toast($"{e.Title} failed to open (see log)"); }
        });
    }
}

/// <summary>Queue of actions to run on Unity's main thread (drained every frame by the host behaviour).</summary>
internal static class MainThread
{
    static readonly System.Collections.Concurrent.ConcurrentQueue<Action> Queue = new();
    public static void Post(Action a) { if (a != null) Queue.Enqueue(a); }
    public static void Drain()
    {
        int n = 0;
        while (n++ < 64 && Queue.TryDequeue(out var a))
        {
            try { a(); } catch (Exception e) { Plugin.L.LogError("Main-thread task failed: " + e); }
        }
    }
}
