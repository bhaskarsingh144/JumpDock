// Temporary debug tool — inspects Windows destination files + jump store.
using System;
using System.Collections.Generic;
using System.IO;

public static class DestDebug
{
    public static int Main(string[] args)
    {
        string mode = args.Length > 0 ? args[0] : "summary";
        List<WindowsDestinations.DestinationFile> files = null;
        try { files = WindowsDestinations.LoadAll(); }
        catch (Exception ex) { Console.WriteLine("LoadAll failed: " + ex); }
        Console.WriteLine("== destination files: " + (files == null ? -1 : files.Count));
        if (files == null) return 1;

        if (mode == "summary")
        {
            foreach (var f in files)
            {
                if (f == null) continue;
                Summarize(f);
            }
            return 0;
        }
        if (mode == "file")
        {
            string needle = args.Length > 1 ? args[1] : "";
            foreach (var f in files)
            {
                if (f == null) continue;
                if (f.Name.IndexOf(needle, StringComparison.OrdinalIgnoreCase) < 0 &&
                    !ContentHas(f, needle))
                    continue;
                Dump(f, 40);
            }
            return 0;
        }
        if (mode == "dock")
        {
            var cfg = DockConfigStore.Load(null);
            Console.WriteLine("== dock items: " + (cfg.items == null ? 0 : cfg.items.Count));
            foreach (var it in cfg.items)
            {
                if (it == null) continue;
                var info = WindowsAppId.Resolve(it);
                Console.WriteLine("-- " + it.name + "  lnk=" + it.lnk);
                Console.WriteLine("   exe=" + (info.Exe ?? "") + " aumid=" + (info.Aumid ?? ""));
                Console.WriteLine("   appIds=[" + string.Join(", ", info.AppIds.ToArray()) + "]");
                List<JumpItem> items = null;
                try { items = WindowsJumpList.CollectFor(it); }
                catch (Exception ex) { Console.WriteLine("   CollectFor threw: " + ex.Message); }
                Console.WriteLine("   CollectFor=" + (items == null ? -1 : items.Count));
                if (items != null)
                {
                    int i = 0;
                    foreach (var ji in items)
                    {
                        if (i++ >= 6) { Console.WriteLine("   ..."); break; }
                        Console.WriteLine("   [" + ji.kind + "] " + ji.title + " -> " + ji.target + (ji.args != null ? " args=" + ji.args : ""));
                    }
                }
            }
            return 0;
        }
        if (mode == "push")
        {
            string want = args.Length > 1 ? args[1] : "";
            var cfg = DockConfigStore.Load(null);
            var store = new JumpListStore();
            foreach (var it in cfg.items)
            {
                if (it == null || !string.Equals(it.name, want, StringComparison.OrdinalIgnoreCase))
                    continue;
                var before = Directory.GetFiles(
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                        @"Microsoft\Windows\Recent\CustomDestinations"));
                Console.WriteLine("pushing " + it.name);
                if (args.Length > 2 && args[2] == "testpin")
                {
                    foreach (var old in new List<JumpItem>(store.For(it.name).pinned))
                        store.Unpin(it.name, old.target);
                    string tf = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "DestDebug.cs");
                    string xe = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "DestDebug.exe");
                    store.Pin(it.name, new JumpItem { kind = "file", title = "DestDebug.cs", target = tf });
                    store.Pin(it.name, new JumpItem { kind = "app", title = "DestDebug task", target = xe, args = "--test" });
                    Console.WriteLine("  pinned test items: " + tf + " + " + xe);
                }
                if (args.Length > 2 && args[2] == "testunpin")
                {
                    foreach (var old in new List<JumpItem>(store.For(it.name).pinned))
                        store.Unpin(it.name, old.target);
                    Console.WriteLine("  unpinned all for " + it.name);
                }
                WindowsJumpWriter.Debug = true;
                WindowsJumpWriter.PushPins(it, store);
                var after = Directory.GetFiles(
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                        @"Microsoft\Windows\Recent\CustomDestinations"));
                foreach (var f in after)
                {
                    bool isNew = Array.IndexOf(before, f) < 0;
                    var fi = new FileInfo(f);
                    if (isNew || (DateTime.Now - fi.LastWriteTime).TotalSeconds < 30)
                        Console.WriteLine("  file: " + fi.Name + "  " + fi.Length + "b  " + fi.LastWriteTime);
                }
                return 0;
            }
            Console.WriteLine("dock item not found: " + want);
            return 1;
        }
        if (mode == "collect")
        {
            foreach (var name in new[] { "PotPlayer", "Cursor", "VLC", "VS Code", "MongoDB Compass", "Firefox", "Edge", "Chrome" })
            {
                List<JumpItem> items = null;
                try { items = WindowsJumpList.CollectFor(name); }
                catch (Exception ex) { Console.WriteLine("CollectFor " + name + " threw: " + ex.Message); }
                Console.WriteLine("== CollectFor " + name + ": " + (items == null ? -1 : items.Count));
                if (items != null)
                {
                    int i = 0;
                    foreach (var it in items)
                    {
                        if (i++ >= 10) { Console.WriteLine("   ..."); break; }
                        Console.WriteLine("   [" + it.kind + "] " + it.title + " -> " + it.target);
                    }
                }
            }
            return 0;
        }
        if (mode == "appid")
        {
            ResolveAppIds(files);
            return 0;
        }
        if (mode == "brute")
        {
            BruteIdentities(files);
            return 0;
        }
        if (mode == "sweep")
        {
            SweepExes(files);
            return 0;
        }
        return 0;
    }

    private static void SweepExes(List<WindowsDestinations.DestinationFile> files)
    {
        var fileSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in files)
        {
            if (f == null || string.IsNullOrEmpty(f.Name)) continue;
            string n = f.Name;
            foreach (string suf in new[] { ".automaticDestinations-ms", ".customDestinations-ms" })
                if (n.EndsWith(suf, StringComparison.OrdinalIgnoreCase))
                    n = n.Substring(0, n.Length - suf.Length);
            fileSet.Add(n);
        }
        var roots = new List<string>
        {
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs"),
            @"C:\Program Files\DAUM",
            @"C:\Program Files\VideoLAN",
            @"C:\Program Files\JetBrains",
            @"C:\Program Files\MongoDB Compass",
            @"C:\Program Files\Mozilla Firefox",
            @"C:\Program Files\Firefox Developer Edition",
            @"C:\Program Files\Microsoft VS Code",
            @"C:\Program Files\Google\Chrome\Application",
            Environment.SystemDirectory
        };
        var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int tested = 0, hits = 0;
        foreach (string root in roots)
        {
            if (string.IsNullOrEmpty(root) || !Directory.Exists(root)) continue;
            IEnumerable<string> exes;
            try { exes = Directory.GetFiles(root, "*.exe", SearchOption.AllDirectories); }
            catch { continue; }
            foreach (string exe in exes)
            {
                if (!seenPaths.Add(exe)) continue;
                tested++;
                foreach (string ident in IdentityCandidates(null, exe))
                {
                    string id = AppIdFor(ident);
                    if (id != null && fileSet.Contains(id))
                    {
                        hits++;
                        Console.WriteLine(id + "  <-  " + ident);
                    }
                }
            }
        }
        Console.WriteLine("sweep done: tested=" + tested + " hits=" + hits);
    }

    private static void BruteIdentities(List<WindowsDestinations.DestinationFile> files)
    {
        var fileSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in files)
        {
            if (f == null || string.IsNullOrEmpty(f.Name)) continue;
            string n = f.Name;
            foreach (string suf in new[] { ".automaticDestinations-ms", ".customDestinations-ms" })
                if (n.EndsWith(suf, StringComparison.OrdinalIgnoreCase))
                    n = n.Substring(0, n.Length - suf.Length);
            fileSet.Add(n);
        }
        string[] words = new string[]
        {
            "PotPlayer", "PotPlayer64", "PotPlayerMini64", "PotPlayerMini", "DAUM.PotPlayer",
            "DAUM", "Kakao", "com.daum.potplayer", "PotPlayer-64bit", "potplayer",
            "VLC", "VideoLAN", "VideoLAN.VLC", "vlc", "VLC media player", "media player",
            "org.videolan.vlc", "com.videolan.vlc", "Teams", "MSTeams", "com.microsoft.teams",
            "GitHubDesktop", "GitHub Desktop", "com.squirrel.GitHubDesktop.GitHubDesktop",
            "Discord", "com.squirrel.Discord.Discord", "Slack", "com.squirrel.slack.slack",
            "Postman", "com.squirrel.Postman.Postman", "MongoDB Compass", "Compass",
            "IntelliJ IDEA", "jetbrains.intellij.idea", "idea64", "Anysphere.Cursor",
            "Cursor", "Firefox", "Mozilla Firefox", "firefox"
        };
        foreach (string w in words)
        {
            string id = AppIdFor(w);
            if (id != null && fileSet.Contains(id))
                Console.WriteLine("HIT '" + w + "' -> " + id);
        }
        // path-form brute for common exe locations
        string[] paths = new string[]
        {
            @"C:\Program Files\DAUM\PotPlayer\PotPlayer64.exe",
            @"C:\Program Files\DAUM\PotPlayer\PotPlayer.exe",
            @"C:\Program Files\DAUM\PotPlayer\PotPlayerMini.exe",
            @"C:\Program Files (x86)\DAUM\PotPlayer\PotPlayerMini64.exe",
            @"C:\Program Files (x86)\VideoLAN\VLC\vlc.exe",
            @"C:\Program Files\VideoLAN\VLC\vlc.exe",
            @"C:\Program Files\Mozilla Firefox\firefox.exe",
            @"C:\Program Files\Firefox Developer Edition\firefox.exe"
        };
        foreach (string p in paths)
            foreach (string ident in IdentityCandidates(null, p))
            {
                string id = AppIdFor(ident);
                if (id != null && fileSet.Contains(id))
                    Console.WriteLine("PATHHIT '" + p + "' ident='" + ident + "' -> " + id);
            }
        Console.WriteLine("brute done");
    }

    // CRC-64 (reflected, poly 0x92C64265D32139A4, init 0, no xorout) over
    // uppercase UTF-16LE bytes — the Windows jump-list AppID derivation.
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

    private static string AppIdFor(string identity)
    {
        if (string.IsNullOrEmpty(identity)) return null;
        byte[] bytes = System.Text.Encoding.Unicode.GetBytes(identity.ToUpperInvariant());
        return Crc64(bytes).ToString("x16");
    }

    // FOLDERID -> filesystem path (longest-prefix normalization candidates).
    private static readonly KeyValuePair<string, string>[] KnownFolders = new KeyValuePair<string, string>[]
    {
        new KeyValuePair<string,string>("{F38BF404-1D43-42F2-9305-67DE0B28FC23}", @"C:\Windows"),
        new KeyValuePair<string,string>("{1AC14E77-02E7-4E5D-B744-2EB1AE5198B7}", @"C:\Windows\System32"),
        new KeyValuePair<string,string>("{905E63B6-C1BF-494E-B29C-65B732D3D21A}", Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles)),
        new KeyValuePair<string,string>("{7C5A40EF-A0FB-4BFC-874A-C0F2E0B9FA8E}", Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86)),
        new KeyValuePair<string,string>("{BAE5394D-1621-460E-8F62-40785D659268}", Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles)),
        new KeyValuePair<string,string>("{F1B32785-6FBA-4FCF-9D55-7B8E7F157091}", Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)),
        new KeyValuePair<string,string>("{3EB685DB-65F9-4CF6-A03A-E3EF65729F3D}", Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData)),
        new KeyValuePair<string,string>("{62AB5D82-FDC1-4DC3-A9DD-070D1D495D97}", Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData)),
        new KeyValuePair<string,string>("{B4BFCC3A-DB2C-424C-B029-7FE99A87C641}", Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory)),
        new KeyValuePair<string,string>("{FDD39AD0-238F-46AF-ADB4-6C85480369C7}", Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)),
        new KeyValuePair<string,string>("{374DE290-123F-4565-9164-39C4925E467B}", Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) + @"\Downloads"),
        new KeyValuePair<string,string>("{33E28130-4E1E-4676-835A-98395C3BC3BB}", Environment.GetFolderPath(Environment.SpecialFolder.MyPictures)),
        new KeyValuePair<string,string>("{4BD8D571-6D19-48D3-BE97-422220080E43}", Environment.GetFolderPath(Environment.SpecialFolder.MyMusic)),
        new KeyValuePair<string,string>("{18989B1D-99B5-455B-841C-AB7C74E4DDFC}", Environment.GetFolderPath(Environment.SpecialFolder.MyVideos)),
        new KeyValuePair<string,string>("{5E6C858F-0E22-4760-9AFE-EA3317B67173}", Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)),
        new KeyValuePair<string,string>("{6D809377-6AF0-444B-8957-A3773F02200E}", Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles)),
    };

    private static IEnumerable<string> IdentityCandidates(string aumid, string exePath)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!string.IsNullOrEmpty(aumid))
        {
            if (seen.Add(aumid)) yield return aumid;
        }
        if (!string.IsNullOrEmpty(exePath))
        {
            string full = exePath;
            if (seen.Add(full)) yield return full;
            string lower = full.ToLowerInvariant();
            // Emit the known-folder form for EVERY FOLDERID that prefixes the
            // path — several GUIDs can map to the same directory.
            foreach (var kf in KnownFolders)
            {
                string root = kf.Value ?? "";
                if (root.Length == 0) continue;
                if (lower.StartsWith(root.ToLowerInvariant() + "\\", StringComparison.Ordinal))
                {
                    string ident = kf.Key + full.Substring(root.Length);
                    if (seen.Add(ident)) yield return ident;
                }
            }
        }
    }

    private static void ResolveAppIds(List<WindowsDestinations.DestinationFile> files)
    {
        var fileSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in files)
        {
            if (f == null || string.IsNullOrEmpty(f.Name)) continue;
            string n = f.Name;
            if (n.EndsWith(".automaticDestinations-ms", StringComparison.OrdinalIgnoreCase))
                n = n.Substring(0, n.Length - ".automaticDestinations-ms".Length);
            else if (n.EndsWith(".customDestinations-ms", StringComparison.OrdinalIgnoreCase))
                n = n.Substring(0, n.Length - ".customDestinations-ms".Length);
            fileSet.Add(n);
        }

        var apps = new List<KeyValuePair<string, string[]>>();
        apps.Add(new KeyValuePair<string,string[]>("Cursor", new[]{ "Anysphere.Cursor", @"C:\Users\Bhaskar Singh\AppData\Local\Programs\cursor\Cursor.exe" }));
        apps.Add(new KeyValuePair<string,string[]>("PotPlayer", new[]{ "", @"C:\Program Files\DAUM\PotPlayer\PotPlayerMini64.exe" }));
        apps.Add(new KeyValuePair<string,string[]>("VLC", new[]{ "", @"C:\Program Files\VideoLAN\VLC\vlc.exe" }));
        apps.Add(new KeyValuePair<string,string[]>("VS Code", new[]{ "Microsoft.VisualStudioCode", @"C:\Users\Bhaskar Singh\AppData\Local\Programs\Microsoft VS Code\Code.exe" }));
        apps.Add(new KeyValuePair<string,string[]>("Edge", new[]{ "MSEdge", @"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe" }));
        apps.Add(new KeyValuePair<string,string[]>("Chrome", new[]{ "Chrome", @"C:\Program Files\Google\Chrome\Application\chrome.exe" }));
        apps.Add(new KeyValuePair<string,string[]>("Firefox", new[]{ "308046B0AF4A39CB", @"C:\Program Files\Mozilla Firefox\firefox.exe" }));
        apps.Add(new KeyValuePair<string,string[]>("FirefoxDev", new[]{ "CA9422711AE1A81C", @"C:\Program Files\Firefox Developer Edition\firefox.exe" }));
        apps.Add(new KeyValuePair<string,string[]>("Devin", new[]{ "Exafunction.Windsurf", @"C:\Users\Bhaskar Singh\AppData\Local\Programs\Devin\Devin.exe" }));
        apps.Add(new KeyValuePair<string,string[]>("Explorer", new[]{ "Microsoft.Windows.Explorer", @"C:\Windows\explorer.exe" }));
        apps.Add(new KeyValuePair<string,string[]>("GitHubDesktop", new[]{ "com.squirrel.GitHubDesktop.GitHubDesktop", @"" }));
        apps.Add(new KeyValuePair<string,string[]>("Discord", new[]{ "com.squirrel.Discord.Discord", @"" }));
        apps.Add(new KeyValuePair<string,string[]>("Slack", new[]{ "com.squirrel.slack.slack", @"" }));
        apps.Add(new KeyValuePair<string,string[]>("IntelliJ", new[]{ "", @"C:\Program Files\JetBrains\IntelliJ IDEA Community Edition 2025.2.1\bin\idea64.exe" }));
        apps.Add(new KeyValuePair<string,string[]>("Compass", new[]{ "", @"C:\Program Files\MongoDB Compass\MongoDBCompass.exe" }));
        apps.Add(new KeyValuePair<string,string[]>("Teams", new[]{ "", @"" }));

        foreach (var app in apps)
        {
            string aumid = app.Value.Length > 0 ? app.Value[0] : null;
            string exe = app.Value.Length > 1 ? app.Value[1] : null;
            bool found = false;
            foreach (string ident in IdentityCandidates(aumid, exe))
            {
                string id = AppIdFor(ident);
                if (id != null && fileSet.Contains(id))
                {
                    Console.WriteLine(app.Key + "  AUMID/path -> " + id + "  ident=" + ident);
                    found = true;
                }
            }
            if (!found)
                Console.WriteLine(app.Key + "  NO MATCH  (aumid='" + (aumid ?? "") + "' exe='" + (exe ?? "") + "')");
        }
    }

    private static bool ContentHas(WindowsDestinations.DestinationFile f, string needle)
    {
        if (f.Entries != null)
            foreach (var e in f.Entries)
            {
                if (e == null) continue;
                string s = (e.Target ?? "") + "|" + (e.Arguments ?? "") + "|" + (e.Description ?? "");
                if (s.IndexOf(needle, StringComparison.OrdinalIgnoreCase) >= 0) return true;
            }
        foreach (var p in f.ExtraPaths ?? new List<string>())
            if ((p ?? "").IndexOf(needle, StringComparison.OrdinalIgnoreCase) >= 0) return true;
        foreach (var u in f.ExtraUrls ?? new List<string>())
            if ((u ?? "").IndexOf(needle, StringComparison.OrdinalIgnoreCase) >= 0) return true;
        return false;
    }

    private static void Summarize(WindowsDestinations.DestinationFile f)
    {
        var exes = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var exts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        int entries = f.Entries == null ? 0 : f.Entries.Count;
        string descs = "";
        if (f.Entries != null)
        {
            foreach (var e in f.Entries)
            {
                if (e == null) continue;
                string t = e.Target ?? "";
                string fn = Path.GetFileName(t);
                string ext = Path.GetExtension(t);
                if (ext.Length > 0) exts[ext.ToLowerInvariant()] = (exts.ContainsKey(ext.ToLowerInvariant()) ? exts[ext.ToLowerInvariant()] : 0) + 1;
                if (fn.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                    exes[fn] = (exes.ContainsKey(fn) ? exes[fn] : 0) + 1;
                if (descs.Length < 120 && !string.IsNullOrEmpty(e.Description))
                    descs += " d=" + e.Description;
            }
        }
        var extList = new List<string>();
        foreach (var kv in exts) extList.Add(kv.Key + "x" + kv.Value);
        var exeList = new List<string>();
        foreach (var kv in exes) exeList.Add(kv.Key + "x" + kv.Value);
        extList.Sort(); exeList.Sort();
        Console.WriteLine((f.Custom ? "C " : "A ") + f.Name +
            " entries=" + entries +
            " paths=" + (f.ExtraPaths == null ? 0 : f.ExtraPaths.Count) +
            " urls=" + (f.ExtraUrls == null ? 0 : f.ExtraUrls.Count) +
            " exts=[" + string.Join(",", extList.ToArray()) + "]" +
            " exes=[" + string.Join(",", exeList.ToArray()) + "]" + descs);
    }

    private static void Dump(WindowsDestinations.DestinationFile f, int max)
    {
        Console.WriteLine("==== " + (f.Custom ? "CUSTOM " : "AUTO ") + f.Name + " ====");
        if (f.StreamNames != null && f.StreamNames.Count > 0)
            Console.WriteLine("-- streams: " + string.Join(", ", f.StreamNames.ToArray()));
        if (f.ExtraPaths != null && f.ExtraPaths.Count > 0)
        {
            Console.WriteLine("-- ExtraPaths:");
            int i = 0;
            foreach (var p in f.ExtraPaths) { if (i++ >= max) break; Console.WriteLine("   " + p); }
        }
        if (f.ExtraUrls != null && f.ExtraUrls.Count > 0)
        {
            Console.WriteLine("-- ExtraUrls:");
            int i = 0;
            foreach (var u in f.ExtraUrls) { if (i++ >= max) break; Console.WriteLine("   " + u); }
        }
        if (f.Entries != null)
        {
            Console.WriteLine("-- Entries:");
            int i = 0;
            foreach (var e in f.Entries)
            {
                if (i++ >= max) { Console.WriteLine("   ..."); break; }
                string a = e.Arguments ?? "";
                if (a.Length > 120) a = a.Substring(0, 120);
                Console.WriteLine("   T=" + e.Target);
                if (a.Length > 0) Console.WriteLine("   A=" + a);
                if (!string.IsNullOrEmpty(e.Description)) Console.WriteLine("   D=" + e.Description);
                if (!string.IsNullOrEmpty(e.IconLocation)) Console.WriteLine("   I=" + e.IconLocation);
            }
        }
    }
}
