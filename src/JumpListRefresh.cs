// JumpDock — per-tile jump list refresh.
using System;
using System.Collections.Generic;

public static class JumpListRefresh
{
    public static void RefreshOne(JumpListStore store, DockConfig cfg, string dockName)
    {
        if (store == null || string.IsNullOrEmpty(dockName))
            return;

        JumpSource source = JumpLists.SourceOf(dockName);
        if (source == JumpSource.None)
        {
            // Generic apps: try Windows destinations (AppID first, content
            // match fallback). Additive merge only — empty harvest keeps
            // persisted pins/recents.
            List<JumpItem> generic = null;
            try { generic = CollectWindows(cfg, dockName); }
            catch { generic = null; }
            if (generic != null && generic.Count > 0)
                store.ReplaceRecents(dockName, generic);
            return;
        }

        var autoTargets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (string.Equals(dockName, "Chrome", StringComparison.OrdinalIgnoreCase))
        {
            var hubs = cfg != null && cfg.hubPins != null ? cfg.hubPins : DockDefaults.DefaultHubPins();
            for (int i = 0; i < hubs.Count; i++)
            {
                if (hubs[i] == null || string.IsNullOrEmpty(hubs[i].url))
                    continue;
                if (!string.IsNullOrEmpty(hubs[i].list) &&
                    !string.Equals(hubs[i].list, "Chrome", StringComparison.OrdinalIgnoreCase))
                    continue;
                string canon = ChromeAppUrl.Canonical(hubs[i].url.Trim());
                if (!string.IsNullOrEmpty(canon))
                    autoTargets.Add(canon);
            }
        }

        store.PrunePins(dockName, autoTargets);

        List<JumpItem> recents = null;
        try
        {
            if (source == JumpSource.WindowsDest)
                recents = CollectWindows(cfg, dockName);
            else
                recents = AppRecents.CollectFor(dockName);
        }
        catch
        {
            recents = null;
        }
        if (recents == null)
            recents = new List<JumpItem>();

        if (source == JumpSource.WindowsDest)
        {
            // Mirror Windows: replace recents with the harvest (empty no-ops).
            store.ReplaceRecents(dockName, recents);
        }
        else
        {
            // ReplaceRecents no-ops when empty (JumpListStore contract).
            store.ReplaceRecents(dockName, recents);
        }

        if (string.Equals(dockName, "Chrome", StringComparison.OrdinalIgnoreCase))
        {
            try { JumpProviderRegistry.SyncHubPins(store, cfg); }
            catch { }
        }
    }

    /// <summary>Collect Windows-destination items for a tile, using its dock
    /// shortcut for AppID resolution when available.</summary>
    private static List<JumpItem> CollectWindows(DockConfig cfg, string dockName)
    {
        DockItem item = null;
        if (cfg != null && cfg.items != null)
        {
            foreach (var it in cfg.items)
            {
                if (it != null && string.Equals(it.name, dockName, StringComparison.OrdinalIgnoreCase))
                {
                    item = it;
                    break;
                }
            }
        }
        return item != null ? WindowsJumpList.CollectFor(item) : WindowsJumpList.CollectFor(dockName);
    }
}
