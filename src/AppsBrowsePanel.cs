// JumpDock — Apps browse/pin grid (Installed / External) for Settings hub.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Windows.Forms;

public sealed class AppsBrowsePanel : Panel
{
    private enum MoreTab { Installed = 0, External = 1 }
    private static MoreTab _sessionTab = MoreTab.Installed;

    private readonly DockForm _host;
    private DockConfig _cfg;
    private readonly string _configPath;
    private int _iconSize;
    private readonly AppIconGrid _grid;
    private readonly DockPreviewStrip _dock;
    private readonly SettingsButton _installed;
    private readonly SettingsButton _external;
    private readonly SettingsButton _refresh;
    private readonly SettingsInput _search;
    private readonly List<AppGridItem> _allItems = new List<AppGridItem>();
    private readonly List<FileSystemWatcher> _watchers = new List<FileSystemWatcher>();
    private readonly System.Windows.Forms.Timer _watchTimer;
    private readonly HashSet<string> _newApps = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    private readonly Stack<Snapshot> _undo = new Stack<Snapshot>();
    private MoreTab _tab;
    private bool _scanning;
    private bool _rescanPending;
    private bool _watchersStarted;
    private string _notice = "";
    private ContextMenuStrip _context;

    public event EventHandler PinsChanged;
    internal event EventHandler StateChanged;
    internal Func<bool> SaveChanges;

    private sealed class Snapshot
    {
        public List<DockItem> Items;
        public List<DockItem> Library;
    }

    public AppsBrowsePanel(DockForm host, DockConfig cfg, string configPath, int iconSize)
    {
        _host = host;
        _cfg = cfg;
        _configPath = configPath;
        _iconSize = iconSize > 0 ? iconSize : DockDefaults.DefaultMoreIconSize;
        _tab = _sessionTab;
        DoubleBuffered = true;
        BackColor = SettingsUi.Bg;
        SetStyle(ControlStyles.ResizeRedraw | ControlStyles.OptimizedDoubleBuffer, true);

        _dock = new DockPreviewStrip();
        _dock.Bind(_cfg);
        _dock.AppDropped += delegate(SettingsDrag d, int index) { DropApp(d, index); };
        _dock.FilesDropped += delegate(string[] files, int index) { AddFiles(files, index); };
        _dock.RemoveRequested += delegate(DockItem item) { RemoveApp(item.name); };
        _dock.ContextRequested += ShowDockContext;

        _installed = new SettingsButton("Installed");
        _external = new SettingsButton("External");
        _installed.Click += delegate { SetTab(MoreTab.Installed); };
        _external.Click += delegate { SetTab(MoreTab.External); };
        _refresh = new SettingsButton("Refresh");
        _refresh.Click += delegate { RefreshCatalog(); };
        _search = new SettingsInput("Search apps", true);
        _search.Box.TextChanged += delegate { ApplyFilter(false); };

        _grid = new AppIconGrid { IconSize = _iconSize, AccentColor = SettingsUi.Accent };
        _grid.BackColor = SettingsUi.Bg;
        _grid.ItemClick += delegate(object s, AppGridItem item) { Launch(item); };
        _grid.PinClick += delegate(object s, AppGridItem item) { AddCatalogApp(item.App, VisibleCount()); };
        _grid.ContextRequested += ShowLibraryContext;
        _grid.DockItemDropped += delegate(SettingsDrag d) { RemoveApp(d.Item.name); };
        _grid.FilesDropped += delegate(string[] files) { AddFiles(files, VisibleCount()); };

        Controls.Add(_dock);
        Controls.Add(_installed);
        Controls.Add(_external);
        Controls.Add(_search);
        Controls.Add(_refresh);
        Controls.Add(_grid);

        _watchTimer = new System.Windows.Forms.Timer { Interval = 900 };
        _watchTimer.Tick += delegate
        {
            _watchTimer.Stop();
            RefreshCatalog();
        };

        Resize += delegate { LayoutChrome(); };
        HandleCreated += delegate
        {
            LayoutChrome();
            ReloadGrid();
            StartWatching();
        };
        UpdateTabs();
    }

    private int P(int v) { return SettingsUi.Px(this, v); }

    private int VisibleCount()
    {
        return _cfg == null || _cfg.items == null ? 0 : Math.Min(DockPinEditor.Capacity(_cfg), _cfg.items.Count);
    }

    internal bool CanUndo { get { return _undo.Count > 0; } }

    public void BindConfig(DockConfig cfg)
    {
        _cfg = cfg;
        _dock.Bind(cfg);
        ReloadGrid();
    }

    public void SetIconSize(int iconSize)
    {
        _iconSize = iconSize > 0 ? iconSize : DockDefaults.DefaultMoreIconSize;
        _grid.IconSize = _iconSize;
    }

    public void FocusSearch()
    {
        try { _search.Box.Focus(); } catch { }
    }

    internal void ClearSearch()
    {
        _search.Box.Text = "";
    }

    internal bool HasSearch { get { return _search.Box.TextLength > 0; } }
    internal bool ContainsFocusText() { return _search.Box.Focused; }

    private void SetTab(MoreTab tab)
    {
        if (_tab == tab) return;
        _tab = tab;
        _sessionTab = tab;
        UpdateTabs();
        ReloadGrid(false);
    }

    private void UpdateTabs()
    {
        _installed.Selected = _tab == MoreTab.Installed;
        _external.Selected = _tab == MoreTab.External;
        _installed.Quiet = !_installed.Selected;
        _external.Quiet = !_external.Selected;
        _installed.Invalidate();
        _external.Invalidate();
    }

    private int _dockLabelY;
    private int _toolbarY;

    private void LayoutChrome()
    {
        if (_grid == null) return;
        int pad = P(24);
        int w = Math.Max(40, ClientSize.Width - pad * 2);
        int y = P(4);
        _dockLabelY = y;
        y += P(30);
        bool compact = ClientSize.Height < P(560);
        int dockH = _dock.PreferredStripHeight(w, compact);
        _dock.SetBounds(pad, y, w, dockH);
        y += dockH + P(18);
        _toolbarY = y;

        int h = P(38);
        int tabW = P(104);
        _installed.SetBounds(pad, y, tabW, h);
        _external.SetBounds(pad + tabW + P(4), y, tabW, h);
        int refreshW = P(88);
        int right = pad + w;
        _refresh.SetBounds(right - refreshW, y, refreshW, h);
        int searchX = _external.Right + P(12);
        int searchW = _refresh.Left - P(8) - searchX;
        if (searchW < P(140))
        {
            y += h + P(8);
            _search.SetBounds(pad, y, w, h);
        }
        else
            _search.SetBounds(searchX, y, searchW, h);
        _search.Arrange();
        y += h + P(12);
        _grid.SetBounds(pad, y, w, Math.Max(20, ClientSize.Height - y - P(8)));
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        Graphics g = e.Graphics;
        int pad = P(24);
        int w = Math.Max(1, Width - pad * 2);
        string title = "Your dock";
        Font f = SettingsUi.Font(this, 11f, true);
        SettingsUi.Label(g, title, f, new Rectangle(pad, _dockLabelY, P(100), P(24)), SettingsUi.Text, false);
        int count = VisibleCount();
        string capacity = count + " / " + DockPinEditor.Capacity(_cfg);
        SettingsUi.Label(g, capacity, SettingsUi.Font(this, 9.5f, false),
            new Rectangle(pad + P(92), _dockLabelY, P(80), P(24)), SettingsUi.Muted, false);

        string hint = _notice;
        if (string.IsNullOrEmpty(hint))
            hint = "Drag apps here to add or rearrange";
        Rectangle hr = new Rectangle(pad + P(170), _dockLabelY, Math.Max(1, w - P(170)), P(24));
        TextRenderer.DrawText(g, hint, SettingsUi.Font(this, 9.5f, false), hr,
            string.IsNullOrEmpty(_notice) ? SettingsUi.Muted : SettingsUi.Accent,
            TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis |
            TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
    }

    public void ReloadGrid()
    {
        ReloadGrid(true);
    }

    private void ReloadGrid(bool preserve)
    {
        if (_cfg == null) return;
        // Never block the UI on a cold catalog scan — show what we have and let
        // the background scan repopulate via FinishScan → ReloadGrid.
        List<CatalogApp> scan = AppCatalog.PeekScanCache();
        if (scan == null)
        {
            scan = new List<CatalogApp>();
            if (IsHandleCreated) RefreshCatalog();
            else AppCatalog.WarmupScan();
        }
        BuildItems(scan);
        _dock.Bind(_cfg);
        _grid.AccentColor = SettingsUi.Accent;
        LayoutChrome();
        ApplyFilter(preserve);
    }

    private void BuildItems(List<CatalogApp> scan)
    {
        _allItems.Clear();
        int max = DockPinEditor.Capacity(_cfg);
        bool wantExternal = _tab == MoreTab.External;
        var onDock = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var overflow = new List<AppGridItem>();

        if (_cfg.items != null)
        {
            for (int i = 0; i < _cfg.items.Count; i++)
            {
                DockItem di = _cfg.items[i];
                if (di == null) continue;
                if (!string.IsNullOrEmpty(di.name)) onDock.Add(di.name);
                if (i < max) continue;
                CatalogApp cat = AppCatalog.FindByName(scan, di.name) ?? FromDockItem(di);
                overflow.Add(MakeTile(cat, true));
            }
        }
        // Overflow is shared by both tabs so a displaced app is always easy to find.
        if (overflow.Count > 0)
        {
            _allItems.Add(new AppGridItem { IsSection = true, Caption = "Overflow  ·  " + overflow.Count });
            _allItems.AddRange(overflow);
        }

        var candidates = new List<CatalogApp>();
        if (scan != null) candidates.AddRange(scan);
        if (_cfg.libraryItems != null)
        {
            foreach (DockItem custom in _cfg.libraryItems)
            {
                if (custom != null && AppCatalog.FindByName(candidates, custom.name) == null)
                    candidates.Add(FromDockItem(custom));
            }
        }

        var byGroup = new Dictionary<string, List<AppGridItem>>(StringComparer.OrdinalIgnoreCase);
        var groupOrder = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (CatalogApp cat in candidates)
        {
            if (cat == null || string.IsNullOrEmpty(cat.DisplayName)) continue;
            bool isExt = AppCatalog.IsExternal(cat);
            if (wantExternal != isExt) continue;
            if (!isExt && !cat.Installed) continue;
            if (onDock.Contains(cat.DisplayName) || !seen.Add(cat.DisplayName)) continue;
            string group = string.IsNullOrEmpty(cat.Group) ? AppCategories.Other : cat.Group;
            group = wantExternal ? "Web apps" : AppCategories.Resolve(cat.DisplayName, cat.LnkOrExe, group);
            if (!wantExternal && IsRecentInstall(cat)) group = RecentGroup;
            List<AppGridItem> bucket;
            if (!byGroup.TryGetValue(group, out bucket))
            {
                bucket = new List<AppGridItem>();
                byGroup[group] = bucket;
                groupOrder.Add(group);
            }
            bucket.Add(MakeTile(cat, false));
        }

        groupOrder.Sort(delegate(string a, string b)
        {
            if (a == b) return 0;
            if (a == RecentGroup) return -1;
            if (b == RecentGroup) return 1;
            int c = AppCategories.Rank(a).CompareTo(AppCategories.Rank(b));
            if (c != 0) return c;
            return string.Compare(a, b, StringComparison.OrdinalIgnoreCase);
        });

        int available = 0;
        foreach (string group in groupOrder)
        {
            List<AppGridItem> bucket = byGroup[group];
            if (group == RecentGroup)
                bucket.Sort(CompareRecentThenName);
            else
                bucket.Sort(CompareJumpThenName);
            _allItems.Add(new AppGridItem { IsSection = true, Caption = group });
            _allItems.AddRange(bucket);
            available += bucket.Count;
        }
        if (available == 0 && overflow.Count == 0)
        {
            _allItems.Add(new AppGridItem
            {
                IsSection = true,
                Caption = wantExternal ? "No web apps available" : "No other installed apps found"
            });
        }
    }

    private const string RecentGroup = "Recently installed";
    private const int RecentDays = 60;

    private bool IsRecentInstall(CatalogApp cat)
    {
        if (cat == null)
            return false;
        if (_newApps.Contains(cat.DisplayName))
            return true;
        if (cat.InstalledUtc == DateTime.MinValue)
            return false;
        double days = (DateTime.UtcNow - cat.InstalledUtc).TotalDays;
        return days >= -1 && days <= RecentDays;
    }

    private static int CompareRecentThenName(AppGridItem a, AppGridItem b)
    {
        DateTime da = a.App == null ? DateTime.MinValue : a.App.InstalledUtc;
        DateTime db = b.App == null ? DateTime.MinValue : b.App.InstalledUtc;
        int c = db.CompareTo(da);
        if (c != 0) return c;
        return string.Compare(a.Caption, b.Caption, StringComparison.OrdinalIgnoreCase);
    }

    private static CatalogApp FromDockItem(DockItem di)
    {
        return new CatalogApp
        {
            Id = "name:" + di.name,
            DisplayName = di.name,
            Kind = "lnk",
            LnkOrExe = DockConfigStore.Expand(di.lnk),
            IconPath = DockConfigStore.Expand(di.icon),
            Installed = true,
            Group = AppCategories.Other,
            Origin = "retained"
        };
    }

    private static AppGridItem MakeTile(CatalogApp cat, bool pinned)
    {
        string jump = JumpLists.LabelOf(cat.DisplayName);
        return new AppGridItem
        {
            App = cat,
            Caption = cat.DisplayName,
            Subcaption = pinned ? "" : (string.IsNullOrEmpty(jump) ? "" : jump),
            ShowPin = true,
            Pinned = pinned
        };
    }

    private static int CompareJumpThenName(AppGridItem a, AppGridItem b)
    {
        bool ja = JumpLists.Supports(a.App.DisplayName);
        bool jb = JumpLists.Supports(b.App.DisplayName);
        if (ja != jb) return ja ? -1 : 1;
        return string.Compare(a.Caption, b.Caption, StringComparison.OrdinalIgnoreCase);
    }

    private void ApplyFilter(bool preserve)
    {
        string q = (_search.Box.Text ?? "").Trim();
        if (q.Length == 0)
        {
            _grid.SetItems(_allItems, preserve);
            return;
        }
        var filtered = new List<AppGridItem>();
        string section = null;
        foreach (AppGridItem it in _allItems)
        {
            if (it.IsSection) { section = it.Caption; continue; }
            string cap = it.Caption ?? "";
            string sub = it.Subcaption ?? "";
            if (cap.IndexOf(q, StringComparison.OrdinalIgnoreCase) < 0 &&
                sub.IndexOf(q, StringComparison.OrdinalIgnoreCase) < 0)
                continue;
            if (section != null)
            {
                filtered.Add(new AppGridItem { IsSection = true, Caption = section });
                section = null;
            }
            filtered.Add(it);
        }
        if (filtered.Count == 0)
            filtered.Add(new AppGridItem { IsSection = true, Caption = "No apps match \"" + q + "\"" });
        _grid.SetItems(filtered, preserve);
    }

    private Snapshot TakeSnapshot()
    {
        return new Snapshot
        {
            Items = DockPinEditor.CopyAll(_cfg.items),
            Library = DockPinEditor.CopyAll(_cfg.libraryItems)
        };
    }

    private void Restore(Snapshot s)
    {
        _cfg.items = DockPinEditor.CopyAll(s.Items);
        _cfg.libraryItems = DockPinEditor.CopyAll(s.Library);
    }

    private bool Save()
    {
        if (SaveChanges != null) return SaveChanges();
        try
        {
            DockConfigStore.Save(_cfg, _configPath);
            if (_host != null) _host.RefreshPins();
            return true;
        }
        catch { return false; }
    }

    private void Mutate(Func<string> change)
    {
        if (_cfg == null) return;
        Snapshot before = TakeSnapshot();
        string message;
        try { message = change(); }
        catch (Exception ex)
        {
            Restore(before);
            Notify("Could not change dock: " + ex.Message);
            return;
        }
        if (message == null) return;
        _cfg.setupComplete = true;
        if (!Save())
        {
            Restore(before);
            Notify("Could not save changes");
        }
        else
        {
            _undo.Push(before);
            Notify(message);
        }
        AfterChange();
    }

    private void Notify(string message)
    {
        _notice = message ?? "";
        Invalidate();
    }

    private void AfterChange()
    {
        ReloadGrid(true);
        if (PinsChanged != null) PinsChanged(this, EventArgs.Empty);
        if (StateChanged != null) StateChanged(this, EventArgs.Empty);
    }

    internal void Undo()
    {
        if (_undo.Count == 0) return;
        Snapshot before = TakeSnapshot();
        Restore(_undo.Peek());
        if (!Save())
        {
            Restore(before);
            Notify("Could not save changes");
            return;
        }
        _undo.Pop();
        Notify("Undid the last dock change");
        AfterChange();
    }

    private static string PlacementMessage(string name, DockItem displaced)
    {
        if (displaced != null)
            return name + " added  ·  " + displaced.name + " moved to overflow";
        return name + " is on your dock";
    }

    private void ForgetRetained(string name)
    {
        if (_cfg.libraryItems == null) return;
        int i = DockPinEditor.IndexOf(_cfg.libraryItems, name);
        if (i >= 0) _cfg.libraryItems.RemoveAt(i);
    }

    private DockItem ItemFor(CatalogApp app)
    {
        int existing = DockPinEditor.IndexOf(_cfg.items, app.DisplayName);
        if (existing >= 0) return DockPinEditor.Copy(_cfg.items[existing]);
        int retained = DockPinEditor.IndexOf(_cfg.libraryItems, app.DisplayName);
        if (retained >= 0) return DockPinEditor.Copy(_cfg.libraryItems[retained]);
        return AppCatalog.ToDockItem(app);
    }

    internal void AddCatalogApp(CatalogApp app, int index)
    {
        if (app == null) return;
        Mutate(delegate
        {
            DockItem item = ItemFor(app);
            if (item == null) return null;
            DockItem displaced = DockPinEditor.Place(_cfg, item, index);
            ForgetRetained(item.name);
            _newApps.Remove(item.name);
            return PlacementMessage(item.name, displaced);
        });
    }

    internal void DropFromActualDock(SettingsDrag drag, int index)
    {
        int visible = VisibleCount();
        if (index < 0 || index > visible) index = visible;
        // Dropping onto another visible tile on the actual dock moves to that tile's position.
        if (drag != null && drag.FromDock && drag.Item != null)
        {
            int from = DockPinEditor.IndexOf(_cfg.items, drag.Item.name);
            if (from >= 0 && index < visible && from < index)
                index++;
        }
        DropApp(drag, index);
    }

    private void DropApp(SettingsDrag d, int index)
    {
        if (d == null || d.Item == null) return;
        if (!d.FromDock && d.App != null)
        {
            AddCatalogApp(d.App, index);
            return;
        }
        Mutate(delegate
        {
            DockItem displaced = DockPinEditor.Place(_cfg, DockPinEditor.Copy(d.Item), index);
            return d.FromDock ? "Rearranged " + d.Item.name : PlacementMessage(d.Item.name, displaced);
        });
    }

    internal void AddFiles(string[] files, int index)
    {
        if (files == null) return;
        Mutate(delegate
        {
            int added = 0;
            string last = null;
            var displacedNames = new List<string>();
            foreach (string file in files)
            {
                DockItem item = AppCatalog.TryCreateCustomItem(file);
                if (item == null) continue;
                int existing = DockPinEditor.IndexOf(_cfg.items, item.name);
                if (existing >= 0 && existing < VisibleCount()) continue;
                if (existing >= 0) item = DockPinEditor.Copy(_cfg.items[existing]);
                int at = Math.Min(index + added, VisibleCount());
                DockItem displaced = DockPinEditor.Place(_cfg, item, at);
                ForgetRetained(item.name);
                if (displaced != null) displacedNames.Add(displaced.name);
                last = item.name;
                added++;
            }
            if (added == 0)
            {
                Notify("Choose an .exe or .lnk app that is not already on your dock");
                return null;
            }
            string msg = added == 1 ? last + " added to your dock" : added + " apps added to your dock";
            if (displacedNames.Count > 0)
                msg += "  ·  " + string.Join(", ", displacedNames.ToArray()) + " moved to overflow";
            return msg;
        });
    }

    internal void AddCatalogPins(IList<CatalogApp> apps)
    {
        if (apps == null || apps.Count == 0) return;
        Mutate(delegate
        {
            int added = 0;
            int displacedCount = 0;
            foreach (CatalogApp app in apps)
            {
                if (app == null) continue;
                int existing = DockPinEditor.IndexOf(_cfg.items, app.DisplayName);
                if (existing >= 0) continue;
                DockItem item = ItemFor(app);
                if (item == null) continue;
                // Multiple selections fill free slots first; additional apps remain in overflow.
                if (VisibleCount() < DockPinEditor.Capacity(_cfg))
                    DockPinEditor.Place(_cfg, item, VisibleCount());
                else
                {
                    _cfg.items.Add(item);
                    displacedCount++;
                }
                ForgetRetained(item.name);
                added++;
            }
            if (added == 0) return null;
            return added + (added == 1 ? " app added" : " apps added") +
                (displacedCount > 0 ? "  ·  " + displacedCount + " in overflow" : "");
        });
    }

    internal void RemoveApp(string name)
    {
        Mutate(delegate
        {
            int idx = DockPinEditor.IndexOf(_cfg.items, name);
            if (idx < 0) return null;
            DockItem removed = _cfg.items[idx];
            _cfg.items.RemoveAt(idx);
            CatalogApp known = AppCatalog.FindByName(AppCatalog.ScanCached(), name);
            if (known == null || (!known.Installed && !AppCatalog.IsExternal(known)))
            {
                if (_cfg.libraryItems == null) _cfg.libraryItems = new List<DockItem>();
                if (DockPinEditor.IndexOf(_cfg.libraryItems, name) < 0)
                    _cfg.libraryItems.Add(DockPinEditor.Copy(removed));
            }
            return name + " removed from your dock";
        });
    }

    private void MoveApp(string name, int delta)
    {
        Mutate(delegate
        {
            int from = DockPinEditor.IndexOf(_cfg.items, name);
            int to = from + delta;
            if (from < 0 || to < 0 || to >= VisibleCount()) return null;
            DockPinEditor.Move(_cfg, from, to);
            return "Rearranged " + name;
        });
    }

    private ContextMenuStrip NewMenu()
    {
        if (_context != null) { _context.Close(); _context.Dispose(); }
        _context = SettingsUi.Menu();
        _context.Font = SettingsUi.Font(this, 10f, false);
        return _context;
    }

    private void ShowDockContext(DockItem item, Point p)
    {
        ContextMenuStrip m = NewMenu();
        string name = item.name;
        int idx = DockPinEditor.IndexOf(_cfg.items, name);
        SettingsUi.MenuItem(m, "Move left", delegate { MoveApp(name, -1); }).Enabled = idx > 0;
        SettingsUi.MenuItem(m, "Move right", delegate { MoveApp(name, 1); }).Enabled = idx >= 0 && idx < VisibleCount() - 1;
        m.Items.Add(new ToolStripSeparator());
        SettingsUi.MenuItem(m, "Remove from dock", delegate { RemoveApp(name); });
        m.Show(_dock, p);
    }

    private void ShowLibraryContext(AppGridItem item, Point p)
    {
        if (item == null || item.App == null) return;
        ContextMenuStrip m = NewMenu();
        SettingsUi.MenuItem(m, "Open", delegate { Launch(item); });
        SettingsUi.MenuItem(m, "Add to dock", delegate { AddCatalogApp(item.App, VisibleCount()); });
        if (item.Pinned)
            SettingsUi.MenuItem(m, "Remove from overflow", delegate { RemoveApp(item.App.DisplayName); });
        m.Show(_grid, p);
    }

    private void Launch(AppGridItem item)
    {
        if (item == null || item.App == null || item.IsSection) return;
        if (string.Equals(item.App.Kind, "chromeApp", StringComparison.OrdinalIgnoreCase))
            AppCatalog.EnsureChromeApp(item.App);
        string lnk = item.App.LnkOrExe;
        if (!string.IsNullOrEmpty(lnk) && lnk.IndexOf('\n') >= 0)
            lnk = lnk.Split('\n')[0];
        try
        {
            if (!string.IsNullOrEmpty(lnk) && File.Exists(lnk))
                Process.Start(new ProcessStartInfo { FileName = lnk, UseShellExecute = true });
        }
        catch { }
    }

    private void StartWatching()
    {
        if (_watchersStarted) return;
        _watchersStarted = true;
        string[] roots = new string[]
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"Microsoft\Windows\Start Menu\Programs"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), @"Microsoft\Windows\Start Menu\Programs")
        };
        foreach (string root in roots)
        {
            try
            {
                if (!Directory.Exists(root)) continue;
                var w = new FileSystemWatcher(root);
                w.IncludeSubdirectories = true;
                w.NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite;
                w.Created += delegate { QueueRefresh(); };
                w.Deleted += delegate { QueueRefresh(); };
                w.Changed += delegate { QueueRefresh(); };
                w.Renamed += delegate { QueueRefresh(); };
                w.EnableRaisingEvents = true;
                _watchers.Add(w);
            }
            catch { }
        }
    }

    private void QueueRefresh()
    {
        try
        {
            if (IsDisposed || !IsHandleCreated) return;
            BeginInvoke(new Action(delegate
            {
                if (IsDisposed) return;
                _watchTimer.Stop();
                _watchTimer.Start();
            }));
        }
        catch { }
    }

    internal void RefreshCatalog()
    {
        if (IsDisposed || !IsHandleCreated) return;
        if (_scanning) { _rescanPending = true; return; }
        _scanning = true;
        _refresh.Enabled = false;
        _refresh.Text = "Scanning…";
        var thread = new Thread(delegate()
        {
            List<CatalogApp> result = null;
            try { result = AppCatalog.Scan(); }
            catch { }
            try
            {
                BeginInvoke(new Action(delegate { FinishScan(result); }));
            }
            catch { }
        });
        thread.IsBackground = true;
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
    }

    private void FinishScan(List<CatalogApp> result)
    {
        if (IsDisposed) return;
        if (SettingsDrag.Current != null)
        {
            _scanning = false;
            _rescanPending = false;
            _watchTimer.Stop();
            _watchTimer.Start();
            _refresh.Enabled = true;
            _refresh.Text = "Refresh";
            return;
        }
        if (result != null)
        {
            List<CatalogApp> previous = AppCatalog.PeekScanCache();
            var old = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (previous != null)
            foreach (CatalogApp a in previous)
                if (a != null && a.Installed && a.DisplayName != null) old.Add(a.DisplayName);
            if (previous != null)
            foreach (CatalogApp a in result)
                if (a != null && a.Installed && a.DisplayName != null && !old.Contains(a.DisplayName))
                    _newApps.Add(a.DisplayName);
            AppCatalog.ReplaceScanCache(result);
            ReloadGrid(true);
        }
        _scanning = false;
        _refresh.Enabled = true;
        _refresh.Text = "Refresh";
        if (_rescanPending)
        {
            _rescanPending = false;
            RefreshCatalog();
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            foreach (FileSystemWatcher w in _watchers)
            {
                try { w.Dispose(); } catch { }
            }
            _watchers.Clear();
            if (_watchTimer != null) _watchTimer.Dispose();
            if (_context != null) { _context.Dispose(); _context = null; }
        }
        base.Dispose(disposing);
    }
}
