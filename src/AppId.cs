// JumpDock — resolves a dock tile to the Windows jump-list AppID(s) that own
// its .automaticDestinations-ms / .customDestinations-ms files.
//
// Windows names each destination file "<appId>.<kind>-ms" where appId is the
// CRC-64 (poly 0x92C64265D32139A4, reflected, init all-ones, no xorout) of the
// app identity as uppercase UTF-16LE. The identity is the explicit
// AppUserModelID when the app sets one, otherwise the exe path normalized with
// known-folder GUIDs (e.g. "{6D809377-…}\DAUM\PotPlayer\PotPlayerMini64.exe").
// Because the filename IS the identity, resolving it lets us open the app's
// destination files directly instead of guessing from entry contents.
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;

public static class WindowsAppId
{
    public sealed class Info
    {
        public string DockName;
        public string Exe;
        public string Aumid;
        // Identity strings that hash to destination filenames, best first.
        public List<string> Identities = new List<string>();
        // CRC-64 hex stems of those identities (destination file names).
        public List<string> AppIds = new List<string>();
    }

    // FOLDERID -> filesystem path. Several GUIDs alias the same directory
    // (e.g. Program Files), so every match is emitted as a candidate.
    private static readonly KeyValuePair<string, string>[] KnownFolders = BuildKnownFolders();

    private static KeyValuePair<string, string>[] BuildKnownFolders()
    {
        string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        string pfx = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        string lad = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string ad = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        string cad = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        string desk = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        string docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        string prof = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return new[]
        {
            Kv("{F38BF404-1D43-42F2-9305-67DE0B28FC23}", @"C:\Windows"),
            Kv("{1AC14E77-02E7-4E5D-B744-2EB1AE5198B7}", @"C:\Windows\System32"),
            Kv("{905E63B6-C1BF-494E-B29C-65B732D3D21A}", pf),
            Kv("{7C5A40EF-A0FB-4BFC-874A-C0F2E0B9FA8E}", pfx),
            Kv("{BAE5394D-1621-460E-8F62-40785D659268}", pf),
            Kv("{F1B32785-6FBA-4FCF-9D55-7B8E7F157091}", lad),
            Kv("{3EB685DB-65F9-4CF6-A03A-E3EF65729F3D}", ad),
            Kv("{62AB5D82-FDC1-4DC3-A9DD-070D1D495D97}", cad),
            Kv("{B4BFCC3A-DB2C-424C-B029-7FE99A87C641}", desk),
            Kv("{FDD39AD0-238F-4565-9164-39C4925E467B}", docs),
            Kv("{374DE290-123F-4565-9164-39C4925E467B}", Path.Combine(prof, "Downloads")),
            Kv("{33E28130-4E1E-4676-835A-98395C3BC3BB}", Environment.GetFolderPath(Environment.SpecialFolder.MyPictures)),
            Kv("{4BD8D571-6D19-48D3-BE97-422220080E43}", Environment.GetFolderPath(Environment.SpecialFolder.MyMusic)),
            Kv("{18989B1D-99B5-455B-841C-AB7C74E4DDFC}", Environment.GetFolderPath(Environment.SpecialFolder.MyVideos)),
            Kv("{5E6C858F-0E22-4760-9AFE-EA3317B67173}", prof),
            Kv("{6D809377-6AF0-444B-8957-A3773F02200E}", pf),
        };
    }

    private static KeyValuePair<string, string> Kv(string k, string v)
    {
        return new KeyValuePair<string, string>(k, v ?? "");
    }

    // Well-known explicit AppUserModelIDs keyed by exe file name (lowercase).
    // Only entries verified against real destination files on disk belong here;
    // per-install IDs (Firefox) are discovered through shortcut properties.
    private static readonly Dictionary<string, string> KnownAumids = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        { "Cursor.exe", "Anysphere.Cursor" },
        { "Code.exe", "Microsoft.VisualStudioCode" },
        { "msedge.exe", "MSEdge" },
        { "chrome.exe", "Chrome" },
        { "GitHubDesktop.exe", "com.squirrel.GitHubDesktop.GitHubDesktop" },
        { "Discord.exe", "com.squirrel.Discord.Discord" },
        { "DiscordPTB.exe", "com.squirrel.Discord.DiscordPTB" },
        { "DiscordCanary.exe", "com.squirrel.Discord.DiscordCanary" },
        { "Slack.exe", "com.squirrel.slack.slack" },
        { "Windsurf.exe", "Exafunction.Windsurf" },
        { "Devin.exe", "Exafunction.Windsurf" },
        { "explorer.exe", "Microsoft.Windows.Explorer" },
    };

    private static readonly object Gate = new object();
    private static readonly Dictionary<string, Info> Cache = new Dictionary<string, Info>(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, string> AumidCache = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    /// <summary>Resolve a dock tile to its Windows jump-list AppID(s). Cached.</summary>
    public static Info Resolve(DockItem item)
    {
        if (item == null)
            return new Info();
        string key = (item.name ?? "") + "|" + (item.lnk ?? "");
        lock (Gate)
        {
            Info hit;
            if (Cache.TryGetValue(key, out hit))
                return hit;
        }
        var info = ResolveCore(item);
        lock (Gate)
        {
            Cache[key] = info;
        }
        return info;
    }

    public static void Invalidate()
    {
        lock (Gate)
        {
            Cache.Clear();
        }
    }

    private static Info ResolveCore(DockItem item)
    {
        var info = new Info { DockName = item.name ?? "" };
        string lnk = item.lnk ?? "";
        try { lnk = Environment.ExpandEnvironmentVariables(lnk); }
        catch { }
        string exe = null;
        try { exe = JumpLaunch.ResolveExe(lnk); }
        catch { }
        if (string.IsNullOrEmpty(exe) && lnk.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && File.Exists(lnk))
            exe = lnk;
        if (string.IsNullOrEmpty(exe) && File.Exists(lnk))
            exe = lnk;
        info.Exe = exe;

        string aumid = null;
        if (!string.IsNullOrEmpty(exe))
        {
            string file = Path.GetFileName(exe) ?? "";
            if (!KnownAumids.TryGetValue(file, out aumid))
                aumid = ReadShortcutAumid(lnk, item.name, exe);
        }
        info.Aumid = aumid;

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        Action<string> add = delegate(string ident)
        {
            if (string.IsNullOrEmpty(ident) || !seen.Add(ident))
                return;
            info.Identities.Add(ident);
            string id = AppIdFor(ident);
            if (id != null)
                info.AppIds.Add(id);
        };
        add(aumid);
        if (!string.IsNullOrEmpty(exe))
        {
            string full = Path.GetFullPath(exe);
            // Known-folder forms first: Windows normalizes exe paths through
            // FOLDERIDs when deriving the destination AppID.
            foreach (var kf in KnownFolders)
            {
                string root = kf.Value ?? "";
                if (root.Length == 0)
                    continue;
                if (full.StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase))
                    add(kf.Key + full.Substring(root.Length));
            }
            add(full);
        }
        return info;
    }

    /// <summary>Destination files (auto + custom) owned by this app identity.</summary>
    public static List<WindowsDestinations.DestinationFile> OwnedFiles(
        Info info, List<WindowsDestinations.DestinationFile> files)
    {
        var result = new List<WindowsDestinations.DestinationFile>();
        if (info == null || info.AppIds == null || info.AppIds.Count == 0 || files == null)
            return result;
        // Windows writes the AppID hash without zero-padding, so a computed
        // "06dc…" stem appears on disk as "6dc…". Compare normalized stems.
        var wanted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var id in info.AppIds)
            wanted.Add(NormalizeStem(id));
        foreach (var f in files)
        {
            if (f == null || string.IsNullOrEmpty(f.Name))
                continue;
            string stem = f.Name;
            foreach (string suf in new[] { ".automaticDestinations-ms", ".customDestinations-ms" })
            {
                if (stem.EndsWith(suf, StringComparison.OrdinalIgnoreCase))
                {
                    stem = stem.Substring(0, stem.Length - suf.Length);
                    break;
                }
            }
            if (wanted.Contains(NormalizeStem(stem)))
                result.Add(f);
        }
        return result;
    }

    /// <summary>Strip the zero-padding Windows omits from destination file names.</summary>
    public static string NormalizeStem(string s)
    {
        if (string.IsNullOrEmpty(s))
            return "";
        int i = 0;
        while (i < s.Length - 1 && s[i] == '0')
            i++;
        return s.Substring(i);
    }

    /// <summary>CRC-64 AppID for an identity string (public for tests/tools).</summary>
    public static string AppIdFor(string identity)
    {
        if (string.IsNullOrEmpty(identity))
            return null;
        byte[] bytes = System.Text.Encoding.Unicode.GetBytes(identity.ToUpperInvariant());
        return Crc64(bytes).ToString("x16");
    }

    private static ulong Crc64(byte[] data)
    {
        const ulong poly = 0x92C64265D32139A4UL;
        ulong crc = ulong.MaxValue;
        foreach (byte b in data)
        {
            crc ^= b;
            for (int i = 0; i < 8; i++)
                crc = (crc & 1) != 0 ? (crc >> 1) ^ poly : crc >> 1;
        }
        return crc;
    }

    /// <summary>
    /// Read System.AppUserModel.ID from the app's shortcut. Checks the dock lnk
    /// itself, then Start Menu shortcuts whose name or target matches the app.
    /// </summary>
    private static string ReadShortcutAumid(string lnk, string displayName, string exe)
    {
        lock (Gate)
        {
            string key = (exe ?? "") + "|" + (lnk ?? "");
            string cached;
            if (AumidCache.TryGetValue(key, out cached))
                return cached;
        }
        string found = null;
        try
        {
            var candidates = new List<string>();
            if (!string.IsNullOrEmpty(lnk) &&
                string.Equals(Path.GetExtension(lnk), ".lnk", StringComparison.OrdinalIgnoreCase) && File.Exists(lnk))
                candidates.Add(lnk);
            candidates.AddRange(FindMenuShortcuts(displayName, exe));
            foreach (var l in candidates)
            {
                found = ReadAumidProperty(l);
                if (!string.IsNullOrEmpty(found))
                    break;
            }
        }
        catch { }
        lock (Gate)
        {
            AumidCache[(exe ?? "") + "|" + (lnk ?? "")] = found;
        }
        return found;
    }

    private static IEnumerable<string> FindMenuShortcuts(string displayName, string exe)
    {
        var result = new List<string>();
        var dirs = new[]
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.StartMenu), "Programs"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu), "Programs"),
        };
        string exeName = Path.GetFileName(exe ?? "") ?? "";
        string wantName = NormalizeName(displayName);
        string wantExeStem = Path.GetFileNameWithoutExtension(exeName) ?? "";
        foreach (var dir in dirs)
        {
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir))
                continue;
            IEnumerable<string> files;
            try { files = Directory.GetFiles(dir, "*.lnk", SearchOption.AllDirectories); }
            catch { continue; }
            foreach (var f in files)
            {
                string stem = Path.GetFileNameWithoutExtension(f) ?? "";
                if (string.Equals(NormalizeName(stem), wantName, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(stem, wantExeStem, StringComparison.OrdinalIgnoreCase))
                {
                    result.Add(f);
                    if (result.Count >= 4)
                        return result;
                }
            }
        }
        return result;
    }

    private static string NormalizeName(string s)
    {
        if (string.IsNullOrEmpty(s))
            return "";
        return s.Replace(" ", "").Replace("-", "").Replace("_", "");
    }

    /// <summary>Read System.AppUserModel.ID via Shell.Application ExtendedProperty.</summary>
    private static string ReadAumidProperty(string lnkPath)
    {
        try
        {
            var shellAppType = Type.GetTypeFromProgID("Shell.Application");
            if (shellAppType == null)
                return null;
            object shellApp = Activator.CreateInstance(shellAppType);
            string dir = Path.GetDirectoryName(lnkPath) ?? "";
            string file = Path.GetFileName(lnkPath) ?? "";
            object folder = shellAppType.InvokeMember("NameSpace", BindingFlags.InvokeMethod, null, shellApp, new object[] { dir });
            if (folder == null)
                return null;
            object item = folder.GetType().InvokeMember("ParseName", BindingFlags.InvokeMethod, null, folder, new object[] { file });
            if (item == null)
                return null;
            object val = item.GetType().InvokeMember("ExtendedProperty", BindingFlags.InvokeMethod, null, item,
                new object[] { "System.AppUserModel.ID" });
            return val as string;
        }
        catch
        {
            return null;
        }
    }
}
