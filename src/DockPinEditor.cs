using System;
using System.Collections.Generic;

/// <summary>Dock arrangement. The first Capacity items are visible; the rest are overflow.</summary>
internal static class DockPinEditor
{
    public static int Capacity(DockConfig cfg)
    {
        return cfg != null && cfg.maxVisible > 0 ? cfg.maxVisible : DockDefaults.DefaultMaxVisible;
    }

    public static DockItem Copy(DockItem item)
    {
        return item == null ? null : new DockItem { name = item.name, lnk = item.lnk, icon = item.icon };
    }

    public static List<DockItem> CopyAll(IList<DockItem> items)
    {
        var copy = new List<DockItem>();
        if (items != null)
            foreach (DockItem item in items)
                if (item != null) copy.Add(Copy(item));
        return copy;
    }

    public static int IndexOf(IList<DockItem> items, string name)
    {
        if (items == null || name == null) return -1;
        for (int i = 0; i < items.Count; i++)
            if (items[i] != null && string.Equals(items[i].name, name, StringComparison.OrdinalIgnoreCase))
                return i;
        return -1;
    }

    /// <summary>
    /// Insert or move an app into the visible dock. insertion is a boundary in the
    /// original visible list (0..visible count). Returns the app pushed into overflow, if any.
    /// </summary>
    public static DockItem Place(DockConfig cfg, DockItem item, int insertion)
    {
        if (cfg == null || item == null) return null;
        if (cfg.items == null) cfg.items = new List<DockItem>();
        int cap = Capacity(cfg);
        int visible = Math.Min(cap, cfg.items.Count);
        if (insertion < 0) insertion = 0;
        if (insertion > visible) insertion = visible;

        int from = IndexOf(cfg.items, item.name);
        DockItem moving = item;
        bool entering = from < 0 || from >= cap;
        if (from >= 0)
        {
            moving = cfg.items[from];
            cfg.items.RemoveAt(from);
            if (from < insertion) insertion--;
        }

        // Dropping at the end of a full dock still places the dragged app on the dock.
        int limit = Math.Min(cfg.items.Count, cap - 1);
        if (insertion > limit) insertion = limit;
        if (insertion < 0) insertion = 0;
        cfg.items.Insert(insertion, moving);

        if (entering && cfg.items.Count > cap)
            return cfg.items[cap];
        return null;
    }

    public static bool Remove(DockConfig cfg, string name)
    {
        if (cfg == null) return false;
        int i = IndexOf(cfg.items, name);
        if (i < 0) return false;
        cfg.items.RemoveAt(i);
        return true;
    }

    /// <summary>Move an existing item to another item's final position.</summary>
    public static void Move(DockConfig cfg, int from, int to)
    {
        if (cfg == null || cfg.items == null) return;
        if (from < 0 || from >= cfg.items.Count || cfg.items.Count == 0) return;
        if (to < 0) to = 0;
        if (to >= cfg.items.Count) to = cfg.items.Count - 1;
        if (from == to) return;
        DockItem item = cfg.items[from];
        cfg.items.RemoveAt(from);
        cfg.items.Insert(to, item);
    }
}
