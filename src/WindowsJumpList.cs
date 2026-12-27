// JumpDock — Windows destination harvest: maps dock tiles to their
// .automaticDestinations-ms / .customDestinations-ms files via AppID
// resolution (WindowsAppId) and merges entries into the jump list store.
// Content matching remains as a fallback for apps whose AppID cannot be
// resolved from the dock shortcut.
using System;
using System.Collections.Generic;
using System.IO;

public static class WindowsJumpList
{
    public static void Sync(JumpListStore store, List<DockItem> dockItems)
    {
        Sync(store, dockItems, null);
    }

    /// <summary>
    /// Refresh jump data on load: app-history collectors replace their recents,
    /// then every dock tile harvests its Windows destinations (additive — empty
    /// harvest never wipes persisted pins/recents). AppID-resolved files are
    /// authoritative: every entry in them belongs to the tile. Tiles without a
    /// resolved AppID fall back to content matching across all files.
    /// </summary>
    public static void Sync(JumpListStore store, List<DockItem> dockItems, DockConfig cfg)
    {
        if (store == null || dockItems == null)
            return;
        try { AppRecents.Sync(store, cfg); }
        catch { }

        var items = new List<DockItem>();
        var seenNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var it in dockItems)
        {
            if (it == null || string.IsNullOrEmpty(it.name))
                continue;
            if (seenNames.Add(it.name))
                items.Add(it);
        }
        if (items.Count == 0)
            return;

        List<WindowsDestinations.DestinationFile> files = null;
        try { files = WindowsDestinations.LoadAll(); }
        catch { }
        if (files == null)
            files = new List<WindowsDestinations.DestinationFile>();

        var buckets = new Dictionary<string, List<JumpItem>>(StringComparer.OrdinalIgnoreCase);
        var fallbackNames = new List<string>();
        foreach (var it in items)
        {
            List<JumpItem> owned = null;
            try { owned = CollectOwned(it, files); }
            catch { owned = null; }
            if (owned != null && owned.Count > 0)
            {
                buckets[it.name] = owned;
            }
            else
            {
                fallbackNames.Add(it.name);
            }
        }

        // Content-match fallback for tiles whose AppID did not resolve (or whose
        // destination files are empty) — keeps prior behavior for odd cases.
        if (fallbackNames.Count > 0)
        {
            Dictionary<string, List<JumpItem>> generic = null;
            try { generic = CollectForAll(fallbackNames, files); }
            catch { }
            if (generic != null)
            {
                foreach (var kv in generic)
                {
                    List<JumpItem> bucket;
                    if (!buckets.TryGetValue(kv.Key, out bucket))
                    {
                        bucket = new List<JumpItem>();
                        buckets[kv.Key] = bucket;
                    }
                    MergeInto(bucket, kv.Value);
                }
            }
        }

        foreach (var kv in buckets)
        {
            try
            {
                if (kv.Value == null || kv.Value.Count == 0)
                    continue;
                // Mirror the Windows jump list: replace (not merge) so items
                // Windows dropped disappear and MRU order is preserved.
                // ReplaceRecents no-ops on empty, so failed harvests are safe.
                store.ReplaceRecents(kv.Key, kv.Value);
            }
            catch { }
        }
    }

    /// <summary>Items harvested from the tile's AppID-owned destination files.</summary>
    private static List<JumpItem> CollectOwned(DockItem item,
        List<WindowsDestinations.DestinationFile> files)
    {
        // Chrome-app tiles launch through a wrapper lnk that resolves to the
        // host browser exe — harvesting would pull the browser's whole jump
        // list. Their items come from hub pins / app recents instead.
        if (JumpLaunch.InferKind(item.name, item.lnk) == DockKind.ChromeApp)
            return null;
        var info = WindowsAppId.Resolve(item);
        if (info == null || info.AppIds == null || info.AppIds.Count == 0)
            return null;
        var owned = WindowsAppId.OwnedFiles(info, files);
        if (owned.Count == 0)
            return null;
        var app = new WindowsDestinations.AppIdentity { Name = item.name, Exe = info.Exe };
        var list = WindowsDestinations.ConvertOwned(app, owned);
        return list != null ? list.recent : null;
    }

    /// <summary>
    /// Collect Windows destination items for one dock tile. Prefers AppID-owned
    /// files; merges content-matched harvest for robustness. Does not mutate the
    /// store. Empty list on failure — callers must not wipe.
    /// </summary>
    public static List<JumpItem> CollectFor(DockItem item)
    {
        if (item == null || string.IsNullOrEmpty(item.name))
            return new List<JumpItem>();
        var files = WindowsDestinations.LoadAll();
        var result = new List<JumpItem>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        List<JumpItem> owned = null;
        try { owned = CollectOwned(item, files); }
        catch { owned = null; }
        if (owned != null)
            MergeInto(result, owned, seen);
        // Content-match supplement: catches entries in files we could not
        // attribute by AppID (e.g. apps recording under a second identity).
        var generic = CollectFor(item.name, files);
        MergeInto(result, generic, seen);
        return result;
    }

    /// <summary>Name-only collect (no dock shortcut): content-match fallback.</summary>
    public static List<JumpItem> CollectFor(string dockName)
    {
        if (string.IsNullOrEmpty(dockName))
            return new List<JumpItem>();
        return CollectFor(dockName, WindowsDestinations.LoadAll());
    }

    /// <summary>Collect for one dock tile from an already-parsed file set.</summary>
    internal static List<JumpItem> CollectFor(string dockName, List<WindowsDestinations.DestinationFile> files)
    {
        if (string.IsNullOrEmpty(dockName))
            return new List<JumpItem>();
        var all = CollectForAll(new[] { dockName }, files);
        List<JumpItem> items;
        if (all != null && all.TryGetValue(dockName, out items) && items != null)
            return items;
        return new List<JumpItem>();
    }

    private static void MergeInto(List<JumpItem> dst, List<JumpItem> src)
    {
        MergeInto(dst, src, null);
    }

    private static void MergeInto(List<JumpItem> dst, List<JumpItem> src, HashSet<string> seen)
    {
        if (dst == null || src == null)
            return;
        if (seen == null)
            seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var it in src)
        {
            if (it == null || string.IsNullOrEmpty(it.target))
                continue;
            string key = it.target.Trim() + "\n" + (it.args ?? "");
            if (!seen.Add(key))
                continue;
            dst.Add(it);
            if (dst.Count >= 120)
                break;
        }
    }

    /// <summary>
    /// Harvest destination files for many dock tiles in a single pass over the
    /// parsed files. A file serves a tile when any entry's exe (target or exe
    /// path inside arguments) maps to the tile name — via the known exe→tile
    /// map or a generic exe-name match. Returns tile name → merged items.
    /// </summary>
    internal static Dictionary<string, List<JumpItem>> CollectForAll(
        IList<string> names, List<WindowsDestinations.DestinationFile> files)
    {
        var result = new Dictionary<string, List<JumpItem>>(StringComparer.OrdinalIgnoreCase);
        if (names == null || files == null)
            return result;
        var wanted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var n in names)
        {
            if (!string.IsNullOrEmpty(n))
                wanted.Add(n);
        }
        if (wanted.Count == 0)
            return result;

        var seenTargets = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in files)
        {
            if (file == null || file.Custom || file.Entries == null)
                continue;
            Dictionary<string, string> served = null;
            foreach (var e in file.Entries)
            {
                if (e == null)
                    continue;
                if (served == null)
                    served = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                MatchEntryNames(e, wanted, served);
            }
            if (served == null || served.Count == 0)
                continue;
            var oneFile = new List<WindowsDestinations.DestinationFile> { file };
            foreach (var pair in served)
            {
                var app = new WindowsDestinations.AppIdentity { Name = pair.Key, Exe = pair.Value };
                JumpList list;
                try { list = WindowsDestinations.Convert(app, oneFile); }
                catch { continue; }
                if (list == null || list.recent == null)
                    continue;
                List<JumpItem> bucket;
                if (!result.TryGetValue(pair.Key, out bucket))
                {
                    bucket = new List<JumpItem>();
                    result[pair.Key] = bucket;
                }
                HashSet<string> seen;
                if (!seenTargets.TryGetValue(pair.Key, out seen))
                {
                    seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    seenTargets[pair.Key] = seen;
                }
                foreach (var item in list.recent)
                {
                    if (item == null || string.IsNullOrEmpty(item.target))
                        continue;
                    if (!seen.Add(item.target.Trim()))
                        continue;
                    bucket.Add(item);
                    if (bucket.Count >= 120)
                        break;
                }
            }
        }
        return result;
    }

    /// <summary>Record which wanted dock names a single entry's exe(s) serve.</summary>
    private static void MatchEntryNames(WindowsDestinations.DestinationEntry e,
        HashSet<string> wanted, Dictionary<string, string> served)
    {
        ConsiderExe(served, wanted, WindowsDestinations.FileName(e.Target), e.Target);
        string argExe = ExeFromArgs(e.Arguments);
        if (argExe != null)
            ConsiderExe(served, wanted, WindowsDestinations.FileName(argExe), argExe);
    }

    private static void ConsiderExe(Dictionary<string, string> served, HashSet<string> wanted,
        string fileName, string exePath)
    {
        if (string.IsNullOrEmpty(fileName))
            return;
        string mapped = DockNameForExe(fileName);
        if (mapped != null && wanted.Contains(mapped) && !served.ContainsKey(mapped))
            served[mapped] = exePath;
        string stem = Path.GetFileNameWithoutExtension(fileName);
        if (!string.IsNullOrEmpty(stem) && wanted.Contains(stem) && !served.ContainsKey(stem))
            served[stem] = exePath;
    }

    private static string ExeFromArgs(string args)
    {
        string p = WindowsDestinations.ExtractPathArg(args);
        if (string.IsNullOrEmpty(p))
            return null;
        return string.Equals(Path.GetExtension(p), ".exe", StringComparison.OrdinalIgnoreCase) ? p : null;
    }

    /// <summary>Maps an executable file name to a dock tile name (for tests / harvest).</summary>
    public static string DockNameForExe(string exeFileName)
    {
        if (string.IsNullOrEmpty(exeFileName))
            return null;
        string exe = Path.GetFileName(exeFileName) ?? "";
        if (ContainsExe(exe, "idea64.exe") || ContainsExe(exe, "idea.exe"))
            return "IntelliJ IDEA";
        if (ContainsExe(exe, "Cursor.exe"))
            return "Cursor";
        if (ContainsExe(exe, "Code.exe"))
            return "VS Code";
        if (ContainsExe(exe, "chrome.exe"))
            return "Chrome";
        if (exe.IndexOf("msedge", StringComparison.OrdinalIgnoreCase) >= 0)
            return "Edge";
        if (exe.IndexOf("notepad++", StringComparison.OrdinalIgnoreCase) >= 0)
            return "Notepad++";
        if (exe.IndexOf("GitHubDesktop", StringComparison.OrdinalIgnoreCase) >= 0)
            return "GitHub Desktop";
        if (exe.IndexOf("MongoDBCompass", StringComparison.OrdinalIgnoreCase) >= 0)
            return "MongoDB Compass";
        if (ContainsExe(exe, "Lens.exe"))
            return "Lens";
        if (ContainsExe(exe, "explorer.exe"))
            return "File Explorer";
        if (ContainsExe(exe, "vlc.exe"))
            return "VLC";
        if (ContainsExe(exe, "PotPlayerMini64.exe") || ContainsExe(exe, "PotPlayer64.exe")
            || ContainsExe(exe, "PotPlayerMini.exe") || ContainsExe(exe, "PotPlayer.exe"))
            return "PotPlayer";
        return null;
    }

    private static bool ContainsExe(string file, string name)
    {
        return string.Equals(file, name, StringComparison.OrdinalIgnoreCase);
    }
}
