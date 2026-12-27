// JumpDock — parses Windows Automatic/Custom Destinations (.automaticDestinations-ms)
// into DestinationFile/DestinationEntry records and converts them to JumpList items.
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text.RegularExpressions;
using STATSTG = System.Runtime.InteropServices.ComTypes.STATSTG;

public static class WindowsDestinations
{
    public sealed class DestinationEntry
    {
        public string Target;
        public string Arguments;
        public string Description;
        public string IconLocation;
    }

    public sealed class DestinationFile
    {
        public bool Custom;
        public string Name;
        public List<DestinationEntry> Entries = new List<DestinationEntry>();
        // Raw URLs / paths scraped from DestList (and lnk) stream bytes.
        public List<string> ExtraUrls = new List<string>();
        public List<string> ExtraPaths = new List<string>();
        // All storage stream names (debug / diagnostics).
        public List<string> StreamNames = new List<string>();
    }

    public sealed class AppIdentity
    {
        public string Name;
        public string Exe;
    }

    [DllImport("ole32.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
    private static extern int StgOpenStorage(string pwcsName, IntPtr pstgPriority, uint grfMode, IntPtr snbExclude, uint reserved, out IStorage ppstgOpen);

    [ComImport, Guid("0000000b-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IStorage
    {
        void CreateStream(string n, uint m, uint a, uint b, out IStream s);
        void OpenStream(string n, IntPtr r1, uint m, uint r2, out IStream s);
        void CreateStorage(string n, uint m, uint a, uint b, out IStorage s);
        void OpenStorage(string n, IStorage p, uint m, IntPtr snb, uint r, out IStorage s);
        void CopyTo(uint c, IntPtr i, IntPtr snb, IStorage d);
        void MoveElementTo(string n, IStorage d, string nn, uint f);
        void Commit(uint f);
        void Revert();
        void EnumElements(uint a, IntPtr b, uint c, out IEnumSTATSTG e);
        void DestroyElement(string n);
        void RenameElement(string o, string nn);
        void SetElementTimes(string n, IntPtr c, IntPtr a, IntPtr m);
        void SetClass(ref Guid clsid);
        void SetStateBits(uint b, uint mask);
        void Stat(out STATSTG s, uint f);
    }

    [ComImport, Guid("0000000d-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IEnumSTATSTG
    {
        [PreserveSig]
        int Next(uint celt, out STATSTG rgelt, out uint pceltFetched);
        void Skip(uint celt);
        void Reset();
        void Clone(out IEnumSTATSTG ppenum);
    }

    private const uint STGM_READ_EXCLUSIVE = 0x00000010;
    private const int MaxEntriesPerFile = 120;
    private const int MaxStreamsPerFile = 250;
    private const int CacheMs = 45000;

    private static readonly object CacheGate = new object();
    private static List<DestinationFile> _cache;
    private static int _cacheTick;
    private static bool _refreshing;

    public static string FileName(string path)
    {
        if (string.IsNullOrEmpty(path))
            return "";
        return Path.GetFileName(path) ?? "";
    }

    /// <summary>
    /// All parsed destination files under Recent\AutomaticDestinations and
    /// Recent\CustomDestinations. Results are cached (~45s); when the cache
    /// expires the stale list is returned immediately while a background
    /// thread reparses. Do not mutate the returned list.
    /// </summary>
    public static List<DestinationFile> LoadAll()
    {
        lock (CacheGate)
        {
            if (_cache != null)
            {
                int age = Environment.TickCount - _cacheTick;
                if (age >= 0 && age < CacheMs)
                    return _cache;
                KickRefresh();
                return _cache;
            }
        }
        return LoadAllCore();
    }

    /// <summary>Populate the cache ahead of first use (parses on a background thread).</summary>
    public static void Warmup()
    {
        var t = new System.Threading.Thread((System.Threading.ThreadStart)delegate
        {
            try { LoadAll(); }
            catch { }
        });
        t.IsBackground = true;
        t.Start();
    }

    public static void Invalidate()
    {
        lock (CacheGate)
        {
            _cache = null;
            _cacheTick = 0;
        }
    }

    private static void KickRefresh()
    {
        lock (CacheGate)
        {
            if (_refreshing)
                return;
            _refreshing = true;
        }
        var t = new System.Threading.Thread(delegate()
        {
            try { LoadAllCore(); }
            catch { }
            finally
            {
                lock (CacheGate) { _refreshing = false; }
            }
        });
        t.IsBackground = true;
        t.Start();
    }

    private static List<DestinationFile> LoadAllCore()
    {
        var files = new List<DestinationFile>();
        string root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            @"Microsoft\Windows\Recent");
        string auto = Path.Combine(root, "AutomaticDestinations");
        if (Directory.Exists(auto))
        {
            foreach (var path in Directory.GetFiles(auto, "*.automaticDestinations-ms"))
            {
                try { ParseStorage(path, false, files); }
                catch { }
            }
        }
        string custom = Path.Combine(root, "CustomDestinations");
        if (Directory.Exists(custom))
        {
            foreach (var path in Directory.GetFiles(custom, "*.customDestinations-ms"))
            {
                try { ParseRaw(path, true, files); }
                catch { }
            }
        }
        lock (CacheGate)
        {
            _cache = files;
            _cacheTick = Environment.TickCount;
        }
        return files;
    }

    /// <summary>
    /// Convert the entries of the given destination files into jump items for one app.
    /// Only items that resolve to <see cref="AppIdentity.Name"/> are kept.
    /// </summary>
    public static JumpList Convert(AppIdentity app, List<DestinationFile> files)
    {
        var list = new JumpList();
        if (app == null || string.IsNullOrEmpty(app.Name) || files == null)
            return list;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in files)
        {
            if (file == null)
                continue;
            if (file.Custom)
            {
                ConvertRaw(app, file, list, seen);
                continue;
            }
            bool sawChrome = false;
            bool sawEdge = false;
            foreach (var e in file.Entries)
            {
                if (e == null)
                    continue;
                string dock, kind, target, title;
                if (!MapEntry(app, e, out dock, out kind, out target, out title))
                    continue;
                // Entries in a destination file belong to that file's app. Bare
                // file/folder items resolve to "File Explorer" — inherit the
                // owning app instead (taskbar parity for players, IDEs, etc.).
                bool own = dock != null &&
                    string.Equals(dock, app.Name, StringComparison.OrdinalIgnoreCase);
                bool inherited = dock != null &&
                    string.Equals(dock, "File Explorer", StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(app.Name, "File Explorer", StringComparison.OrdinalIgnoreCase);
                if (!own && !inherited)
                    continue;
                if (string.Equals(dock, "Chrome", StringComparison.OrdinalIgnoreCase))
                    sawChrome = true;
                if (string.Equals(dock, "Edge", StringComparison.OrdinalIgnoreCase))
                    sawEdge = true;
                AddItem(list, seen, kind, title, target);
            }
            string urlDock = sawChrome ? "Chrome" : (sawEdge ? "Edge" : null);
            bool explorerFile = file.Name != null &&
                file.Name.StartsWith("f01b4d95cf55d32a", StringComparison.OrdinalIgnoreCase);
            if (explorerFile)
            {
                if (string.Equals(app.Name, "File Explorer", StringComparison.OrdinalIgnoreCase))
                {
                    foreach (var p in file.ExtraPaths)
                        AddPathItem(list, seen, app.Name, p);
                }
            }
            else if (urlDock != null && string.Equals(urlDock, app.Name, StringComparison.OrdinalIgnoreCase))
            {
                foreach (var url in file.ExtraUrls)
                    AddUrlItem(list, seen, urlDock, url);
            }
        }
        return list;
    }

    /// <summary>
    /// Convert entries of files already known to belong to the app (resolved by
    /// AppID). Every entry maps to an item — no exe/content matching. Works for
    /// both automatic (recent docs) and custom (tasks/pins) destination files.
    /// </summary>
    public static JumpList ConvertOwned(AppIdentity app, List<DestinationFile> files)
    {
        var list = new JumpList();
        if (app == null || files == null)
            return list;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in files)
        {
            if (file == null || file.Entries == null)
                continue;
            // Order entries by the DestList stream sequence — that is the MRU
            // order the taskbar jump list displays. Entries missing from
            // DestList keep their relative order after the listed ones.
            var order = DestListOrder(file);
            var indexed = new List<KeyValuePair<int, DestinationEntry>>();
            for (int i = 0; i < file.Entries.Count; i++)
                indexed.Add(new KeyValuePair<int, DestinationEntry>(i, file.Entries[i]));
            indexed.Sort(delegate(KeyValuePair<int, DestinationEntry> a, KeyValuePair<int, DestinationEntry> b)
            {
                int c = OrderOf(order, a.Value).CompareTo(OrderOf(order, b.Value));
                return c != 0 ? c : a.Key.CompareTo(b.Key);
            });
            foreach (var pair in indexed)
            {
                var e = pair.Value;
                if (e == null)
                    continue;
                MapOwnedEntry(e, list, seen);
            }
        }
        return list;
    }

    private static Dictionary<string, int> DestListOrder(DestinationFile file)
    {
        var map = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        if (file == null || file.ExtraPaths == null)
            return map;
        for (int i = 0; i < file.ExtraPaths.Count; i++)
        {
            string p = NormalizeOrderKey(file.ExtraPaths[i]);
            if (p.Length > 0 && !map.ContainsKey(p))
                map[p] = i;
        }
        return map;
    }

    private static int OrderOf(Dictionary<string, int> order, DestinationEntry e)
    {
        if (order == null || order.Count == 0 || e == null)
            return int.MaxValue;
        string p = WindowsDestinations.ExtractPathArg(e.Arguments);
        if (string.IsNullOrEmpty(p))
            p = e.Target ?? "";
        p = NormalizeOrderKey(p);
        int idx;
        return p.Length > 0 && order.TryGetValue(p, out idx) ? idx : int.MaxValue;
    }

    private static string NormalizeOrderKey(string path)
    {
        if (string.IsNullOrEmpty(path))
            return "";
        try { return Path.GetFullPath(path.Trim().Trim('"')).ToLowerInvariant(); }
        catch { return path.Trim().Trim('"').ToLowerInvariant(); }
    }

    private static void MapOwnedEntry(DestinationEntry e, JumpList list, HashSet<string> seen)
    {
        string target = e.Target ?? "";
        string args = e.Arguments ?? "";
        string desc = e.Description ?? "";
        string url = ExtractUrl(args);
        if (!string.IsNullOrEmpty(url))
        {
            url = JumpStrings.CleanUrl(url);
            if (!string.IsNullOrEmpty(url))
                AddOwned(list, seen, "url", TitleFor(desc, "url", url), url, null);
            return;
        }
        string pathArg = ExtractPathArg(args);
        if (!string.IsNullOrEmpty(pathArg))
        {
            // Keep dead paths too — the taskbar still lists them.
            bool dir = Directory.Exists(pathArg) ||
                (!File.Exists(pathArg) && pathArg.EndsWith("\\", StringComparison.Ordinal));
            AddOwned(list, seen, dir ? "folder" : "file",
                TitleFor(desc, dir ? "folder" : "file", pathArg), pathArg, null);
            return;
        }
        if (target.Length == 0)
            return;
        string ext = Path.GetExtension(target) ?? "";
        if (!ext.Equals(".exe", StringComparison.OrdinalIgnoreCase))
        {
            bool dir = Directory.Exists(target);
            AddOwned(list, seen, dir ? "folder" : "file",
                TitleFor(desc, dir ? "folder" : "file", target), target, null);
            return;
        }
        // exe target: a launchable task — keep args so it opens faithfully.
        // Dead exe paths stay too: the taskbar still lists them.
        if (args.Length == 0 && desc.Length == 0)
            return; // the app itself, not a jump item
        string title = desc.Length > 0 ? desc : (Path.GetFileNameWithoutExtension(target) ?? target);
        AddOwned(list, seen, "app", title, target, args.Length > 0 ? args : null);
    }

    private static string TitleFor(string desc, string kind, string target)
    {
        if (!string.IsNullOrEmpty(desc))
            return desc;
        return JumpLaunch.DisplayNameFromTarget(kind, target);
    }

    private static void AddOwned(JumpList list, HashSet<string> seen, string kind,
        string title, string target, string args)
    {
        if (string.IsNullOrEmpty(target) || string.IsNullOrEmpty(kind))
            return;
        string key = target.Trim() + "\n" + (args ?? "");
        if (!seen.Add(key))
            return;
        list.recent.Add(new JumpItem { kind = kind, title = title, target = target, args = args });
    }

    private static void ConvertRaw(AppIdentity app, DestinationFile file, JumpList list, HashSet<string> seen)
    {
        string name = file.Name ?? "";
        bool chromeFile = name.IndexOf("chrome", StringComparison.OrdinalIgnoreCase) >= 0;
        bool explorerFile = name.StartsWith("f01b4d95cf55d32a", StringComparison.OrdinalIgnoreCase);
        if (chromeFile && string.Equals(app.Name, "Chrome", StringComparison.OrdinalIgnoreCase))
        {
            foreach (var url in file.ExtraUrls)
                AddUrlItem(list, seen, "Chrome", url);
        }
        else if (explorerFile && string.Equals(app.Name, "File Explorer", StringComparison.OrdinalIgnoreCase))
        {
            foreach (var p in file.ExtraPaths)
                AddPathItem(list, seen, "File Explorer", p);
        }
    }

    private static void AddItem(JumpList list, HashSet<string> seen, string kind, string title, string target)
    {
        if (string.IsNullOrEmpty(target) || string.IsNullOrEmpty(kind))
            return;
        if (!seen.Add(target.Trim()))
            return;
        list.recent.Add(new JumpItem { kind = kind, title = title, target = target });
    }

    private static void AddPathItem(JumpList list, HashSet<string> seen, string dock, string path)
    {
        if (string.IsNullOrEmpty(path))
            return;
        bool dir = Directory.Exists(path);
        if (!dir && !File.Exists(path))
            return;
        AddItem(list, seen, dir ? "folder" : "file",
            JumpLaunch.DisplayNameFromTarget(dir ? "folder" : "file", path), path);
    }

    private static void AddUrlItem(JumpList list, HashSet<string> seen, string dock, string url)
    {
        url = JumpStrings.CleanUrl(url);
        if (url == null)
            return;
        string classified = ChromeAppUrl.Classify(url);
        // Reclassified URLs belong to a different dock tile — skip unless it is
        // still the app being converted (caller only passes matching urlDock).
        string effective = classified ?? dock;
        if (!string.Equals(effective, dock, StringComparison.OrdinalIgnoreCase))
            return;
        string canon = classified != null ? ChromeAppUrl.Canonical(url) : url;
        if (string.IsNullOrEmpty(canon))
            canon = url;
        string title = classified != null
            ? ChromeAppUrl.Title(canon, null)
            : JumpLaunch.DisplayNameFromTarget("url", canon);
        AddItem(list, seen, "url", title, canon);
    }

    /// <summary>
    /// Resolve one destination entry to (dockName, kind, target, title).
    /// dockName is the tile the item belongs to; may differ from app.Name for
    /// reclassified chrome-app URLs. Returns false when the entry carries no item.
    /// </summary>
    private static bool MapEntry(AppIdentity app, DestinationEntry e,
        out string dockName, out string kind, out string itemTarget, out string title)
    {
        dockName = kind = itemTarget = title = null;
        string target = e.Target ?? "";
        string args = e.Arguments ?? "";
        string desc = e.Description ?? "";
        string exe = Path.GetFileName(target) ?? "";

        dockName = WindowsJumpList.DockNameForExe(exe);
        bool exeMatch = app != null && app.Exe != null && exe.Length > 0 &&
            string.Equals(exe, Path.GetFileName(app.Exe) ?? "", StringComparison.OrdinalIgnoreCase);
        if (dockName == null && exeMatch)
            dockName = app.Name;
        if (dockName == null)
        {
            if (target.Length > 0 && !target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
                (Directory.Exists(target) || File.Exists(target)))
            {
                dockName = "File Explorer";
                bool dir0 = Directory.Exists(target);
                kind = dir0 ? "folder" : "file";
                itemTarget = target;
                title = JumpLaunch.DisplayNameFromTarget(kind, itemTarget);
                return true;
            }
            return false;
        }

        string pathFromArgs = ExtractPathArg(args);
        string urlFromArgs = ExtractUrl(args);
        if (!string.IsNullOrEmpty(urlFromArgs))
        {
            kind = "url";
            itemTarget = ChromeAppUrl.Canonical(urlFromArgs);
            string extra = ChromeAppUrl.Classify(urlFromArgs);
            title = extra != null
                ? ChromeAppUrl.Title(itemTarget, desc)
                : JumpLaunch.DisplayNameFromTarget("url", itemTarget);
            if (extra != null)
                dockName = extra;
            return true;
        }
        if (!string.IsNullOrEmpty(pathFromArgs) && (Directory.Exists(pathFromArgs) || File.Exists(pathFromArgs)))
        {
            bool dir = Directory.Exists(pathFromArgs);
            kind = dir ? "folder" : "file";
            itemTarget = pathFromArgs;
            title = JumpLaunch.DisplayNameFromTarget(kind, itemTarget);
            return true;
        }
        if (target.Length > 0 && !target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            if (Directory.Exists(target) || File.Exists(target))
            {
                bool dir = Directory.Exists(target);
                kind = dir ? "folder" : "file";
                itemTarget = target;
                title = JumpLaunch.DisplayNameFromTarget(kind, itemTarget);
                return true;
            }
        }
        return false;
    }

    private static void ParseStorage(string path, bool custom, List<DestinationFile> files)
    {
        var copy = Path.Combine(Path.GetTempPath(), "wadest_" + Path.GetFileName(path));
        File.Copy(path, copy, true);
        IStorage stg;
        if (StgOpenStorage(copy, IntPtr.Zero, STGM_READ_EXCLUSIVE, IntPtr.Zero, 0, out stg) != 0)
            return;
        IEnumSTATSTG enm = null;
        try
        {
            stg.EnumElements(0, IntPtr.Zero, 0, out enm);
            var shellType = Type.GetTypeFromProgID("WScript.Shell");
            if (shellType == null)
                return;
            object shell = Activator.CreateInstance(shellType);
            var file = new DestinationFile
            {
                Custom = custom,
                Name = Path.GetFileName(path) ?? ""
            };
            int entries = 0;
            int seen = 0;
            while (entries < MaxEntriesPerFile && seen < MaxStreamsPerFile)
            {
                STATSTG s;
                uint fetched;
                if (enm.Next(1, out s, out fetched) != 0 || fetched == 0)
                    break;
                IStream stm;
                try { stg.OpenStream(s.pwcsName, IntPtr.Zero, STGM_READ_EXCLUSIVE, 0, out stm); }
                catch { continue; }
                byte[] buf;
                try { buf = ReadStream(stm, (int)Math.Min(s.cbSize, 800000)); }
                finally { Marshal.ReleaseComObject(stm); }
                if (buf == null || buf.Length < 8)
                    continue;
                file.StreamNames.Add(s.pwcsName ?? "");
                file.ExtraUrls.AddRange(JumpStrings.HttpUrls(buf));
                if (s.pwcsName == "DestList")
                {
                    file.ExtraPaths.AddRange(JumpStrings.WinPaths(buf));
                    continue;
                }
                if (buf[0] != 0x4C)
                    continue;
                seen++;
                string target, args, desc, icon;
                if (!ParseLnk(shellType, shell, buf, out target, out args, out desc, out icon))
                    continue;
                file.Entries.Add(new DestinationEntry
                {
                    Target = target,
                    Arguments = args,
                    Description = desc,
                    IconLocation = icon
                });
                entries++;
            }
            files.Add(file);
        }
        finally
        {
            if (enm != null) Marshal.ReleaseComObject(enm);
            Marshal.ReleaseComObject(stg);
            try { File.Delete(copy); } catch { }
        }
    }

    private static void ParseRaw(string path, bool custom, List<DestinationFile> files)
    {
        byte[] buf;
        try { buf = File.ReadAllBytes(path); }
        catch { return; }
        var file = new DestinationFile
        {
            Custom = custom,
            Name = Path.GetFileName(path) ?? "",
            ExtraUrls = JumpStrings.HttpUrls(buf),
            ExtraPaths = JumpStrings.WinPaths(buf)
        };
        if (custom)
            ParseEmbeddedLnks(buf, file);
        files.Add(file);
    }

    /// <summary>
    /// Parse the embedded .lnk entries of an existing customDestinations file
    /// (by AppID stem). Used to preserve a app's tasks/pins across rewrites —
    /// ICustomDestinationList.BeginList does not return user tasks.
    /// </summary>
    public static List<DestinationEntry> ReadCustomEntries(string appIdStem)
    {
        var result = new List<DestinationEntry>();
        if (string.IsNullOrEmpty(appIdStem))
            return result;
        string dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            @"Microsoft\Windows\Recent\CustomDestinations");
        // Windows omits leading zeros in the AppID filename stem.
        string unpadded = WindowsAppId.NormalizeStem(appIdStem);
        string path = Path.Combine(dir, appIdStem + ".customDestinations-ms");
        if (!File.Exists(path) && unpadded != appIdStem)
            path = Path.Combine(dir, unpadded + ".customDestinations-ms");
        byte[] buf;
        try { buf = File.ReadAllBytes(path); }
        catch { return result; }
        var file = new DestinationFile { Custom = true, Name = Path.GetFileName(path) };
        ParseEmbeddedLnks(buf, file);
        return file.Entries;
    }

    // .customDestinations-ms is not OLE storage: a small header followed by raw
    // .lnk blobs, each starting with the 8-byte LNK signature
    // 4C 00 00 00 01 14 02 00. Slice each blob to the next signature (or EOF)
    // and parse it like a storage stream.
    private static readonly byte[] LnkSig = new byte[] { 0x4C, 0x00, 0x00, 0x00, 0x01, 0x14, 0x02, 0x00 };

    private static void ParseEmbeddedLnks(byte[] buf, DestinationFile file)
    {
        if (buf == null || buf.Length < LnkSig.Length + 0x50)
            return;
        var shellType = Type.GetTypeFromProgID("WScript.Shell");
        if (shellType == null)
            return;
        object shell = null;
        try { shell = Activator.CreateInstance(shellType); }
        catch { return; }
        int entries = 0;
        for (int i = 0; i + LnkSig.Length <= buf.Length && entries < MaxEntriesPerFile; i++)
        {
            if (!MatchAt(buf, i))
                continue;
            int end = buf.Length;
            for (int j = i + LnkSig.Length; j + LnkSig.Length <= buf.Length; j++)
            {
                if (MatchAt(buf, j))
                {
                    end = j;
                    break;
                }
            }
            byte[] blob = new byte[end - i];
            Buffer.BlockCopy(buf, i, blob, 0, blob.Length);
            string target, args, desc, icon;
            if (ParseLnk(shellType, shell, blob, out target, out args, out desc, out icon))
            {
                file.Entries.Add(new DestinationEntry
                {
                    Target = target,
                    Arguments = args,
                    Description = desc,
                    IconLocation = icon
                });
                entries++;
            }
            i = end - 1;
        }
    }

    private static bool MatchAt(byte[] buf, int i)
    {
        for (int k = 0; k < LnkSig.Length; k++)
            if (buf[i + k] != LnkSig[k])
                return false;
        return true;
    }

    private static bool ParseLnk(Type shellType, object shell, byte[] buf,
        out string target, out string args, out string desc, out string icon)
    {
        target = args = desc = icon = "";
        var tmp = Path.Combine(Path.GetTempPath(), "jdjl_" + Guid.NewGuid().ToString("N") + ".lnk");
        try
        {
            File.WriteAllBytes(tmp, buf);
            var sc = shellType.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { tmp });
            var st = sc.GetType();
            target = st.InvokeMember("TargetPath", BindingFlags.GetProperty, null, sc, null) as string ?? "";
            args = st.InvokeMember("Arguments", BindingFlags.GetProperty, null, sc, null) as string ?? "";
            desc = st.InvokeMember("Description", BindingFlags.GetProperty, null, sc, null) as string ?? "";
            icon = st.InvokeMember("IconLocation", BindingFlags.GetProperty, null, sc, null) as string ?? "";
            return true;
        }
        catch
        {
            return false;
        }
        finally
        {
            try { File.Delete(tmp); } catch { }
        }
    }

    internal static string ExtractUrl(string args)
    {
        var m = Regex.Match(args ?? "", @"https?://[^\s""]+", RegexOptions.IgnoreCase);
        return m.Success ? m.Value.TrimEnd('"', ',', '.') : null;
    }

    internal static string ExtractPathArg(string args)
    {
        if (string.IsNullOrEmpty(args))
            return null;
        var uri = Regex.Match(args, @"file:///([^""\s]+)", RegexOptions.IgnoreCase);
        if (uri.Success)
        {
            try
            {
                var raw = "file:///" + uri.Groups[1].Value;
                var u = new Uri(Uri.UnescapeDataString(raw));
                return u.LocalPath;
            }
            catch { }
        }
        var quoted = Regex.Match(args, "\"([A-Za-z]:\\\\[^\"]+)\"");
        if (quoted.Success)
            return quoted.Groups[1].Value;
        var bare = Regex.Match(args, @"([A-Za-z]:\\[^\s""]+)");
        return bare.Success ? bare.Groups[1].Value : null;
    }

    private static byte[] ReadStream(IStream stm, int size)
    {
        var buf = new byte[size];
        int got = 0;
        var tmp = new byte[8192];
        IntPtr pRead = Marshal.AllocHGlobal(8);
        try
        {
            while (got < size)
            {
                int ask = Math.Min(tmp.Length, size - got);
                stm.Read(tmp, ask, pRead);
                int n = Marshal.ReadInt32(pRead);
                if (n <= 0)
                    break;
                Buffer.BlockCopy(tmp, 0, buf, got, n);
                got += n;
            }
        }
        finally
        {
            Marshal.FreeHGlobal(pRead);
        }
        if (got == size)
            return buf;
        var slim = new byte[got];
        Buffer.BlockCopy(buf, 0, slim, 0, got);
        return slim;
    }
}
