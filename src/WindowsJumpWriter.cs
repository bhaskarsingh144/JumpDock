// JumpDock — writes JumpDock pins back into the app's Windows custom jump
// list via ICustomDestinationList, so pins made in JumpDock also appear on the
// app's taskbar jump list (and vice versa on next harvest).
//
// Flow per push: SetAppID(identity) → BeginList (returns the app's current
// custom items) → re-add preserved items → append our pins → AppendKnownCategory
// (Recent) → CommitList. Existing items the user removed from JumpDock (tracked
// in the store's synced set) are not resurrected.
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;

public static class WindowsJumpWriter
{
    internal static bool Debug;
    private const int MaxWrittenItems = 12;

    private static readonly object Gate = new object();
    private static readonly Dictionary<string, ThreadState> Pending = new Dictionary<string, ThreadState>(StringComparer.OrdinalIgnoreCase);

    private sealed class ThreadState
    {
        public DockItem Item;
        public JumpListStore Store;
        public bool Queued;
        public bool Running;
    }

    /// <summary>Queue a debounced push of the app's current pins to Windows.</summary>
    public static void PushPinsAsync(DockItem item, JumpListStore store)
    {
        if (item == null || store == null || string.IsNullOrEmpty(item.name))
            return;
        lock (Gate)
        {
            ThreadState st;
            if (!Pending.TryGetValue(item.name, out st))
            {
                st = new ThreadState();
                Pending[item.name] = st;
            }
            st.Item = item;
            st.Store = store;
            if (st.Running)
            {
                st.Queued = true;
                return;
            }
            st.Running = true;
        }
        var t = new System.Threading.Thread(delegate() { Worker(item.name); });
        t.IsBackground = true;
        t.Start();
    }

    private static void Worker(string name)
    {
        try
        {
            // Debounce: let rapid pin/unpin bursts settle.
            System.Threading.Thread.Sleep(700);
            for (;;)
            {
                DockItem item;
                JumpListStore store;
                lock (Gate)
                {
                    ThreadState st;
                    if (!Pending.TryGetValue(name, out st))
                        return;
                    item = st.Item;
                    store = st.Store;
                    st.Queued = false;
                }
                try { PushPins(item, store); }
                catch { }
                lock (Gate)
                {
                    ThreadState st2;
                    if (!Pending.TryGetValue(name, out st2))
                        return;
                    if (!st2.Queued)
                    {
                        Pending.Remove(name);
                        return;
                    }
                }
            }
        }
        catch { }
    }

    /// <summary>Synchronously rebuild the app's Windows custom jump list.</summary>
    public static void PushPins(DockItem item, JumpListStore store)
    {
        if (item == null || store == null || string.IsNullOrEmpty(item.name))
            return;
        var info = WindowsAppId.Resolve(item);
        if (info == null || info.Identities == null || info.Identities.Count == 0)
            return;
        var list = store.For(item.name);
        var pins = list != null ? list.pinned : null;
        var synced = store.SyncedTargets(item.name);
        var removed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (synced != null)
        {
            foreach (var s in synced)
            {
                if (!TargetInPins(s, pins))
                    removed.Add(NormalizeTarget(s));
            }
        }
        string identity;
        string stem;
        PickIdentity(info, out identity, out stem);
        if (identity == null)
            return;
        PushIdentity(identity, stem, pins, removed, store, item.name);
    }

    /// <summary>
    /// Choose the identity whose AppID actually owns destination files on disk.
    /// Apps can resolve to several candidate identities (AUMID + path forms);
    /// committing under the wrong one would write an orphaned file the app's
    /// taskbar jump list never reads.
    /// </summary>
    private static void PickIdentity(WindowsAppId.Info info, out string identity, out string stem)
    {
        identity = null;
        stem = null;
        if (info == null || info.Identities == null || info.Identities.Count == 0)
            return;
        string root = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            @"Microsoft\Windows\Recent");
        int best = -1;
        long bestScore = -1;
        for (int i = 0; i < info.Identities.Count && i < info.AppIds.Count; i++)
        {
            string s = info.AppIds[i];
            // Windows omits leading zeros in destination file names.
            string unpadded = WindowsAppId.NormalizeStem(s);
            long score = 0;
            score += FileScore(Path.Combine(root, "AutomaticDestinations", s + ".automaticDestinations-ms"));
            score += FileScore(Path.Combine(root, "CustomDestinations", s + ".customDestinations-ms"));
            if (unpadded != s)
            {
                score += FileScore(Path.Combine(root, "AutomaticDestinations", unpadded + ".automaticDestinations-ms"));
                score += FileScore(Path.Combine(root, "CustomDestinations", unpadded + ".customDestinations-ms"));
            }
            if (score > bestScore)
            {
                bestScore = score;
                best = i;
            }
        }
        if (best < 0)
            best = 0; // no files yet — first identity (AUMID or primary path form)
        identity = info.Identities[best];
        stem = info.AppIds[best];
        if (Debug) Console.Error.WriteLine("[w] picked ident=" + identity + " stem=" + stem + " score=" + bestScore);
    }

    private static long FileScore(string path)
    {
        try
        {
            if (!File.Exists(path))
                return 0;
            long len = new FileInfo(path).Length;
            return len > 24 ? 6 : 2; // 24b ≈ empty list shell
        }
        catch { return 0; }
    }

    private static void PushIdentity(string identity, string stem, List<JumpItem> pins,
        HashSet<string> removed, JumpListStore store, string dockName)
    {
        {
            ICustomDestinationList dl = null;
            try
            {
                dl = (ICustomDestinationList)new DestinationList();
                dl.SetAppID(identity);
                uint maxSlots;
                Guid iidArray = IID_IObjectArray;
                object existingObj;
                int hr = dl.BeginList(out maxSlots, ref iidArray, out existingObj);
                if (Debug) Console.Error.WriteLine("[w] BeginList hr=0x" + hr.ToString("x8") + " max=" + maxSlots + " ident=" + identity);
                if (hr != 0)
                {
                    Abort(dl);
                    return;
                }
                var existing = existingObj as IObjectArray;

                var destColl = NewCollection();
                var linkColl = NewCollection();
                var preservedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                int preserved = 0;

                // Preserve the app's existing tasks/pins by re-adding the entries
                // parsed from its current customDestinations file — BeginList does
                // not return user tasks, so without this CommitList would wipe them.
                var fileEntries = WindowsDestinations.ReadCustomEntries(stem);
                if (Debug) Console.Error.WriteLine("[w] file entries=" + (fileEntries == null ? -1 : fileEntries.Count));
                if (fileEntries != null)
                {
                    foreach (var e in fileEntries)
                    {
                        if (e == null || preserved >= MaxWrittenItems * 2)
                            continue;
                        string epath = EntryPath(e);
                        if (epath != null && removed.Contains(epath))
                            continue;
                        object obj = CreatePreservedObject(e);
                        if (obj == null)
                            continue;
                        try
                        {
                            if (obj is IShellLinkW)
                            {
                                if (linkColl != null) linkColl.AddObject(obj);
                            }
                            else if (destColl != null)
                            {
                                destColl.AddObject(obj);
                            }
                        }
                        catch { continue; }
                        if (epath != null)
                            preservedPaths.Add(epath);
                        preserved++;
                    }
                }

                // Merge whatever BeginList did return (category destinations).
                if (existing != null)
                {
                    uint count;
                    try { existing.GetCount(out count); }
                    catch { count = 0; }
                    for (uint i = 0; i < count && preserved < MaxWrittenItems * 2; i++)
                    {
                        object shellItem = GetAt(existing, i, IID_IShellItem);
                        if (shellItem == null)
                            shellItem = GetAt(existing, i, IID_IShellLinkW);
                        if (shellItem == null)
                            continue;
                        string path = ItemPath(shellItem, shellItem is IShellItem);
                        if (path != null && (removed.Contains(path) || preservedPaths.Contains(path)))
                            continue;
                        try
                        {
                            if (shellItem is IShellLinkW)
                            {
                                if (linkColl != null) linkColl.AddObject(shellItem);
                            }
                            else if (destColl != null)
                            {
                                destColl.AddObject(shellItem);
                            }
                        }
                        catch { continue; }
                        if (path != null)
                            preservedPaths.Add(path);
                        preserved++;
                    }
                }

                // Our pins: launchable items (exe/tasks) go to user tasks as
                // IShellLink; documents/urls go to the "Pinned" category as
                // IShellItem. Windows rejects category items whose file type
                // the app is not registered to handle (0x80040F03).
                var written = new List<string>();
                if (pins != null)
                {
                    foreach (var pin in pins)
                    {
                        if (pin == null || string.IsNullOrEmpty(pin.target))
                            continue;
                        string norm = NormalizeTarget(pin.target);
                        if (removed.Contains(norm))
                            continue;
                        if (preservedPaths.Contains(norm))
                        {
                            // Already in the Windows list (preserved entry) — still
                            // record it as synced so a later unpin propagates.
                            written.Add(pin.target.Trim());
                            continue;
                        }
                        object shellObj = CreateItemFor(pin, dockName, linkColl != null);
                        if (shellObj == null)
                        {
                            if (Debug) Console.Error.WriteLine("[w] no shellitem for " + pin.target);
                            continue;
                        }
                        try
                        {
                            if (shellObj is IShellLinkW)
                            {
                                if (linkColl != null) linkColl.AddObject(shellObj);
                            }
                            else if (destColl != null)
                            {
                                destColl.AddObject(shellObj);
                            }
                        }
                        catch (Exception ex)
                        {
                            if (Debug) Console.Error.WriteLine("[w] AddObject failed: " + ex.Message);
                            continue;
                        }
                        preservedPaths.Add(norm);
                        written.Add(pin.target.Trim());
                        if (preservedPaths.Count >= MaxWrittenItems)
                            break;
                    }
                }

                uint destCount = 0;
                IObjectArray destArr = null;
                IObjectArray linkArr = null;
                try { if (destColl != null) { destColl.GetCount(out destCount); destArr = (IObjectArray)destColl; } } catch { }
                uint linkCount = 0;
                try { if (linkColl != null) { linkColl.GetCount(out linkCount); linkArr = (IObjectArray)linkColl; } } catch { }

                if (Debug) Console.Error.WriteLine("[w] dest=" + destCount + " link=" + linkCount + " preserved=" + preserved);
                if (linkArr != null && linkCount > 0)
                {
                    int hrTask = dl.AddUserTasks(linkArr);
                    if (Debug) Console.Error.WriteLine("[w] AddUserTasks hr=0x" + hrTask.ToString("x8"));
                }
                if (destArr != null && destCount > 0)
                {
                    int hrCat = dl.AppendCategory("Pinned", destArr);
                    if (Debug) Console.Error.WriteLine("[w] AppendCategory hr=0x" + hrCat.ToString("x8"));
                }
                dl.AppendKnownCategory((int)KnownDestinationCategory.Recent);
                dl.CommitList();

                try { WindowsDestinations.Invalidate(); } catch { }
                // Record what we wrote so future pushes can detect unpins.
                store.SetSyncedTargets(dockName, written);
                return; // committed under this identity — done
            }
            catch
            {
                Abort(dl);
            }
            finally
            {
                Release(dl);
            }
        }
    }

    private static void Abort(ICustomDestinationList dl)
    {
        try { if (dl != null) dl.AbortList(); } catch { }
    }

    private static void Release(ICustomDestinationList dl)
    {
        try { if (dl != null) Marshal.ReleaseComObject(dl); } catch { }
    }

    private static bool TargetInPins(string target, List<JumpItem> pins)
    {
        if (pins == null)
            return false;
        string norm = NormalizeTarget(target);
        foreach (var p in pins)
        {
            if (p != null && string.Equals(NormalizeTarget(p.target), norm, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    internal static string NormalizeTarget(string target)
    {
        if (string.IsNullOrEmpty(target))
            return "";
        string t = target.Trim().Trim('"');
        try
        {
            if (t.StartsWith("http", StringComparison.OrdinalIgnoreCase))
                return (ChromeAppUrl.Canonical(t) ?? t).ToLowerInvariant();
            return Path.GetFullPath(t).TrimEnd('\\').ToLowerInvariant();
        }
        catch
        {
            return t.ToLowerInvariant();
        }
    }

    // ---- item creation ----

    /// <summary>Normalized target path/url of a parsed destination entry.</summary>
    private static string EntryPath(WindowsDestinations.DestinationEntry e)
    {
        if (e == null)
            return null;
        string url = WindowsDestinations.ExtractUrl(e.Arguments);
        if (!string.IsNullOrEmpty(url))
            return NormalizeTarget(url);
        string p = WindowsDestinations.ExtractPathArg(e.Arguments);
        if (!string.IsNullOrEmpty(p))
            return NormalizeTarget(p);
        if (!string.IsNullOrEmpty(e.Target))
            return NormalizeTarget(e.Target);
        return null;
    }

    /// <summary>Rebuild a shell object for an entry preserved from the existing file.</summary>
    private static object CreatePreservedObject(WindowsDestinations.DestinationEntry e)
    {
        if (e == null)
            return null;
        string target = (e.Target ?? "").Trim();
        string args = e.Arguments ?? "";
        string desc = e.Description ?? "";
        string url = WindowsDestinations.ExtractUrl(args);
        if (!string.IsNullOrEmpty(url))
            return CreateUrlItem(url, desc);
        string pathArg = WindowsDestinations.ExtractPathArg(args);
        if (!string.IsNullOrEmpty(pathArg) && (File.Exists(pathArg) || Directory.Exists(pathArg)))
            return CreateShellItem(pathArg);
        if (target.Length == 0)
            return null;
        if (target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            return CreateLinkObject(target, args, desc);
        if (File.Exists(target) || Directory.Exists(target))
            return CreateShellItem(target);
        return null;
    }

    private static object CreateItemFor(JumpItem pin, string dockName, bool allowLinks)
    {
        string target = (pin.target ?? "").Trim();
        if (target.Length == 0)
            return null;
        string kind = pin.kind ?? "";
        bool isExe = target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ||
                     kind.Equals("app", StringComparison.OrdinalIgnoreCase);
        if (isExe)
            return allowLinks ? CreateLinkObject(target, pin.args, pin.title) : null;
        if (kind.Equals("url", StringComparison.OrdinalIgnoreCase) ||
            target.StartsWith("http", StringComparison.OrdinalIgnoreCase))
            return CreateUrlItem(target, pin.title);
        if (File.Exists(target) || Directory.Exists(target))
            return CreateShellItem(target);
        return null;
    }

    private static object CreateShellItem(string pathOrUrl)
    {
        try
        {
            Guid iid = IID_IShellItem;
            IShellItem item;
            int hr = SHCreateItemFromParsingName(pathOrUrl, IntPtr.Zero, ref iid, out item);
            if (hr == 0 && item != null)
                return item;
        }
        catch { }
        return null;
    }

    private static object CreateUrlItem(string url, string title)
    {
        object item = CreateShellItem(url);
        if (item != null)
            return item;
        // Fallback: persist a .url file and reference it.
        try
        {
            string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "JumpDock", "jl");
            Directory.CreateDirectory(dir);
            string safe = Convert.ToBase64String(Encoding.UTF8.GetBytes(url))
                .Replace('/', '_').Replace('+', '-').TrimEnd('=');
            string path = Path.Combine(dir, "u_" + safe.Substring(0, Math.Min(40, safe.Length)) + ".url");
            File.WriteAllText(path, "[InternetShortcut]\r\nURL=" + url + "\r\n");
            return CreateShellItem(path);
        }
        catch { return null; }
    }

    /// <summary>In-memory IShellLink for AddUserTasks (exe launchers / tasks).</summary>
    private static object CreateLinkObject(string exe, string args, string title)
    {
        if (string.IsNullOrEmpty(exe) || !File.Exists(exe))
            return null;
        try
        {
            var link = (IShellLinkW)new ShellLink();
            link.SetPath(exe);
            link.SetArguments(args ?? "");
            link.SetWorkingDirectory(Path.GetDirectoryName(exe) ?? "");
            link.SetIconLocation(exe, 0);
            link.SetShowCmd(0);
            if (!string.IsNullOrEmpty(title))
                link.SetDescription(title);
            // Jump-list links need these flags to be accepted as user tasks.
            try
            {
                var dataList = link as IShellLinkDataListW;
                if (dataList != null)
                {
                    uint flags;
                    dataList.GetFlags(out flags);
                    flags |= 0x00800000; // SLDF_ALLOW_LINK_TO_LINK
                    flags |= 0x00002000; // SLDF_RUNAS_USER
                    dataList.SetFlags(flags);
                }
            }
            catch { }
            // User tasks require PKEY_Title or AddUserTasks rejects the item.
            try
            {
                var ps = link as IPropertyStore;
                if (ps != null && !string.IsNullOrEmpty(title))
                {
                    var pv = new PropVariant(title);
                    try
                    {
                        int h1 = ps.SetValue(PKEY_Title, pv);
                        int h2 = ps.Commit();
                        if (Debug) Console.Error.WriteLine("[w] PKEY_Title set=0x" + h1.ToString("x8") + " commit=0x" + h2.ToString("x8"));
                    }
                    finally { pv.Dispose(); }
                }
                else if (Debug) Console.Error.WriteLine("[w] no propstore or title");
            }
            catch { }
            return link;
        }
        catch { return null; }
    }

    // ---- existing item inspection ----

    private static object GetAt(IObjectArray arr, uint index, Guid iid)
    {
        try
        {
            Guid g = iid;
            object obj;
            arr.GetAt(index, ref g, out obj);
            return obj;
        }
        catch { return null; }
    }

    private static string ItemPath(object shellObj, bool isShellItem)
    {
        try
        {
            if (isShellItem)
            {
                var si = shellObj as IShellItem;
                if (si != null)
                {
                    string name;
                    si.GetDisplayName(0x80058000u, out name); // SIGDN_FILESYSPATH
                    if (!string.IsNullOrEmpty(name))
                        return NormalizeTarget(name);
                }
            }
            var link = shellObj as IShellLinkW;
            if (link != null)
            {
                var sb = new StringBuilder(1024);
                link.GetPath(sb, sb.Capacity, IntPtr.Zero, 0);
                if (sb.Length > 0)
                    return NormalizeTarget(sb.ToString());
            }
        }
        catch { }
        return null;
    }

    // ---- COM interop ----

    private static IObjectCollection NewCollection()
    {
        try { return (IObjectCollection)new EnumerableObjectCollection(); }
        catch { return null; }
    }

    [ComImport, Guid("77f10cf0-3db5-4966-b520-b7c54fd35ed6"), ClassInterface(ClassInterfaceType.None)]
    private class DestinationList { }

    [ComImport, Guid("2d3468c1-36a7-43b6-ac24-d3f02fd9607a"), ClassInterface(ClassInterfaceType.None)]
    private class EnumerableObjectCollection { }

    [ComImport, Guid("00021401-0000-0000-C000-000000000046"), ClassInterface(ClassInterfaceType.None)]
    private class ShellLink { }

    private static readonly Guid IID_IObjectArray = new Guid("92CA9DCD-5622-4BBA-A805-5E9F541BD8C9");
    private static readonly Guid IID_IShellItem = new Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE");
    private static readonly Guid IID_IShellLinkW = new Guid("000214F9-0000-0000-C000-000000000046");

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
    private static extern int SHCreateItemFromParsingName(string pszPath, IntPtr pbc, ref Guid riid, out IShellItem ppv);

    [ComImport, Guid("6332DEBF-87B5-4670-90C0-5E57B408A49E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ICustomDestinationList
    {
        void SetAppID([MarshalAs(UnmanagedType.LPWStr)] string pszAppID);
        [PreserveSig] int BeginList(out uint cMaxSlots, ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out object ppvObject);
        [PreserveSig] int AppendCategory([MarshalAs(UnmanagedType.LPWStr)] string pszCategory, [MarshalAs(UnmanagedType.Interface)] IObjectArray poa);
        void AppendKnownCategory(int category);
        [PreserveSig] int AddUserTasks([MarshalAs(UnmanagedType.Interface)] IObjectArray poa);
        void CommitList();
        void GetRemovedDestinations(ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out object ppvObject);
        void DeleteList([MarshalAs(UnmanagedType.LPWStr)] string pszAppID);
        void AbortList();
    }

    private enum KnownDestinationCategory
    {
        Frequent = 1,
        Recent
    }

    [ComImport, Guid("92CA9DCD-5622-4BBA-A805-5E9F541BD8C9"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IObjectArray
    {
        void GetCount(out uint cObjects);
        void GetAt(uint iIndex, ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out object ppvObject);
    }

    [ComImport, Guid("5632B1A4-E38A-400A-928A-D4CD63230295"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IObjectCollection
    {
        void GetCount(out uint cObjects);
        void GetAt(uint iIndex, ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out object ppvObject);
        void AddObject([MarshalAs(UnmanagedType.Interface)] object pvObject);
        void AddFromArray([MarshalAs(UnmanagedType.Interface)] IObjectArray poaSource);
        void RemoveObject(uint uiIndex);
        void Clear();
    }

    [ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem
    {
        void BindToHandler(IntPtr pbc, ref Guid bhid, ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out object ppv);
        void GetParent(out IShellItem ppsi);
        void GetDisplayName(uint sigdn, [MarshalAs(UnmanagedType.LPWStr)] out string name);
        void GetAttributes(uint sfgaoMask, out uint psfgaoAttribs);
        void Compare(IShellItem psi, uint hint, out int piOrder);
    }

    private static readonly PropertyKey PKEY_Title =
        new PropertyKey(new Guid("F29F85E0-4FF9-1068-AB91-08002B27B3D9"), 2);

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct PropertyKey
    {
        public Guid FormatId;
        public int PropertyId;
        public PropertyKey(Guid formatId, int propertyId)
        {
            FormatId = formatId;
            PropertyId = propertyId;
        }
    }

    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        [PreserveSig] int GetCount(out uint propertyCount);
        [PreserveSig] int GetAt(uint propertyIndex, out PropertyKey key);
        [PreserveSig] int GetValue(PropertyKey key, PropVariant pv);
        [PreserveSig] int SetValue(PropertyKey key, PropVariant pv);
        [PreserveSig] int Commit();
    }

    /// <summary>Minimal PROPVARIANT for VT_LPWSTR values.</summary>
    [StructLayout(LayoutKind.Explicit)]
    private sealed class PropVariant : IDisposable
    {
        [FieldOffset(0)] private readonly ushort _valueType;
        [FieldOffset(8)] private readonly IntPtr _ptr;

        public PropVariant(string value)
        {
            _valueType = 31; // VT_LPWSTR
            _ptr = Marshal.StringToCoTaskMemUni(value ?? "");
        }

        public void Dispose()
        {
            PropVariantClear(this);
            GC.SuppressFinalize(this);
        }

        ~PropVariant() { Dispose(); }

        [DllImport("Ole32.dll", PreserveSig = false)]
        private static extern void PropVariantClear([In, Out] PropVariant pvar);
    }

    [ComImport, Guid("45e2b4ae-b1c3-11d0-b92f-00a0c90312e1"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellLinkDataListW
    {
        [PreserveSig] int AddDataBlock(IntPtr pDataBlock);
        [PreserveSig] int CopyDataBlock(uint dwSig, out IntPtr ppDataBlock);
        [PreserveSig] int RemoveDataBlock(uint dwSig);
        void GetFlags(out uint pdwFlags);
        void SetFlags(uint dwFlags);
    }

    [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszFile, int cchMaxPath, IntPtr pfd, uint fFlags);
        void GetIDList(out IntPtr ppidl);
        void SetIDList(IntPtr pidl);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszFile, int cchMaxName);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszDir, int cchMaxPath);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pszDir);
        void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszArgs, int cchMaxPath);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string pszArgs);
        void GetHotKey(out short wHotKey);
        void SetHotKey(short wHotKey);
        void GetShowCmd(out uint iShowCmd);
        void SetShowCmd(uint iShowCmd);
        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] out StringBuilder pszIconPath, int cchIconPath, out int iIcon);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string pszIconPath, int iIcon);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pszPathRel, uint dwReserved);
        void Resolve(IntPtr hwnd, uint fFlags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string pszFile);
    }
}
