// JumpDock — unified Settings hub (Apps browse + Appearance / Dock / Chrome).
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

public sealed class DockSettingsForm : Form
{
    private readonly DockForm _host;
    private readonly string _configPath;
    private readonly DockConfig _working;
    private readonly SettingsPanel _header;
    private readonly SettingsPanel _nav;
    private readonly SettingsPanel _content;
    private readonly SettingsPanel _footer;
    private readonly SettingsButton[] _navButtons = new SettingsButton[4];
    private readonly SettingsPanel[] _pages = new SettingsPanel[4];
    private readonly List<SettingRow> _appearanceRows = new List<SettingRow>();
    private readonly List<SettingRow> _dockRows = new List<SettingRow>();

    private readonly AppsBrowsePanel _appsBrowse;
    private readonly SettingsButton _addCatalog;
    private readonly SettingsButton _addFile;
    private readonly SettingsButton _close;
    private readonly SettingsButton _done;
    private readonly SettingsButton _undo;
    private readonly SettingsButton _refreshDock;
    private readonly SettingsButton _restart;
    private readonly SettingsButton _exitApp;

    private readonly SettingsChoice _iconSize;
    private readonly SettingsChoice _moreIconSize;
    private readonly SettingsChoice _accent;
    private readonly SettingsChoice _menuScale;
    private readonly SettingsChoice _edge;
    private readonly SettingsStepper _peek;
    private readonly SettingsStepper _maxVisible;
    private readonly SettingsToggle _startWithWindows;

    private readonly ListBox _hubList;
    private readonly SettingsInput _hubTitle;
    private readonly SettingsInput _hubUrl;
    private readonly SettingsButton _hubAdd;
    private readonly SettingsButton _hubRemove;
    private readonly SettingsButton _hubNew;
    private readonly List<HubPin> _hubShown = new List<HubPin>();
    private HubPin _editingHub;
    private string _hubMessage = "";
    private int _chromeEditorY;

    private readonly bool _openApps;
    private readonly bool _firstRunHint;
    private bool _sized;
    private bool _layoutBusy;
    private bool _changed;
    private int _page;
    private string _status = "Ready";
    private bool _statusError;

    public DockConfig Result { get; private set; }

    [DllImport("user32.dll")]
    private static extern bool ReleaseCapture();
    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

    public DockSettingsForm(DockConfig current)
        : this(null, null, current, false, false) { }

    public DockSettingsForm(DockConfig current, bool selectAppsTab, bool firstRunHint)
        : this(null, null, current, selectAppsTab, firstRunHint) { }

    public DockSettingsForm(DockForm host, string configPath, DockConfig current, bool selectAppsTab, bool firstRunHint)
    {
        _host = host;
        _configPath = configPath ?? JumpPaths.DockJsonPath;
        var src = current ?? new DockConfig();
        DockDefaults.Normalize(src);
        _working = Clone(src);
        _openApps = selectAppsTab;
        _firstRunHint = firstRunHint;
        SettingsUi.Accent = DockAccent.FromConfig(_working);

        Text = "JumpDock Settings";
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        TopMost = true;
        AutoScaleMode = AutoScaleMode.None;
        BackColor = SettingsUi.Bg;
        ForeColor = SettingsUi.Text;
        Font = new Font("Segoe UI", 10f);
        KeyPreview = true;
        DoubleBuffered = true;
        Opacity = 0.0;

        _header = new SettingsPanel { BackColor = SettingsUi.Bg };
        _nav = new SettingsPanel { BackColor = SettingsUi.Surface };
        _content = new SettingsPanel { BackColor = SettingsUi.Bg };
        _footer = new SettingsPanel { BackColor = SettingsUi.Surface };
        _header.Paint += PaintHeader;
        _nav.Paint += PaintNav;
        _footer.Paint += PaintFooter;
        _header.MouseDown += DragWindow;
        _nav.MouseDown += DragWindow;

        _close = new SettingsButton("") { Glyph = "close" };
        _close.AccessibleName = "Close settings";
        _close.Click += delegate { Finish(); };
        _header.Controls.Add(_close);

        string[] names = new string[] { "Apps", "Appearance", "Dock", "Chrome" };
        string[] glyphs = new string[] { "apps", "appearance", "dock", "chrome" };
        for (int i = 0; i < 4; i++)
        {
            int index = i;
            var b = new SettingsButton(names[i]) { LeftAlign = true, Quiet = true, Glyph = glyphs[i] };
            b.Click += delegate { ShowPage(index); };
            _navButtons[i] = b;
            _nav.Controls.Add(b);
            _pages[i] = new SettingsPanel { BackColor = SettingsUi.Bg, Visible = false };
            _content.Controls.Add(_pages[i]);
        }
        _pages[1].AutoScroll = true;
        _pages[2].AutoScroll = true;
        SettingsUi.DarkScroll(_pages[1]);
        SettingsUi.DarkScroll(_pages[2]);

        int moreIcon = _working.moreIconSize > 0 ? _working.moreIconSize : DockDefaults.DefaultMoreIconSize;
        _appsBrowse = new AppsBrowsePanel(_host, _working, _configPath, moreIcon);
        _appsBrowse.SaveChanges = StageChanges;
        _appsBrowse.StateChanged += delegate { UpdateFooter(); };
        _pages[0].Controls.Add(_appsBrowse);

        _iconSize = NumberChoice(new int[] { 72, 84, 96, 108, 120, 128 }, _working.iconSize);
        _moreIconSize = NumberChoice(new int[] { 48, 56, 64, 72, 84, 96 }, moreIcon);
        _accent = new SettingsChoice(new string[] { "blue", "teal", "amber", "gray" },
            new string[] { "Blue", "Teal", "Amber", "Gray" });
        _accent.Swatches = true;
        _accent.Value = DockAccent.NormalizeKey(_working.accent);
        _menuScale = new SettingsChoice(new string[] { "normal", "large" }, new string[] { "Normal", "Large" });
        _menuScale.Value = _working.menuScale < 1.07 ? "normal" : "large";

        _iconSize.Changed += delegate { _working.iconSize = int.Parse(_iconSize.Value); SavePreference(); };
        _moreIconSize.Changed += delegate
        {
            _working.moreIconSize = int.Parse(_moreIconSize.Value);
            _appsBrowse.SetIconSize(_working.moreIconSize);
            SavePreference();
        };
        _accent.Changed += delegate
        {
            _working.accent = _accent.Value;
            SettingsUi.Accent = DockAccent.FromConfig(_working);
            _appsBrowse.ReloadGrid();
            SavePreference();
            Invalidate(true);
        };
        _menuScale.Changed += delegate
        {
            _working.menuScale = _menuScale.Value == "normal" ? DockDefaults.MenuScaleNormal : DockDefaults.MenuScaleLarge;
            SavePreference();
        };

        AddRow(1, _appearanceRows, "Dock icon size", "Size of the app icons on your dock.", _iconSize);
        AddRow(1, _appearanceRows, "App library icon size", "Size of the icons in Installed and External.", _moreIconSize);
        AddRow(1, _appearanceRows, "Accent color", "Used for selections and drag-and-drop highlights.", _accent);
        AddRow(1, _appearanceRows, "Jump menu size", "Size of the menu that opens when you right-click a dock app.", _menuScale);

        _edge = new SettingsChoice(new string[] { "top", "bottom" }, new string[] { "Top", "Bottom" });
        _edge.Value = string.Equals(_working.edge, "bottom", StringComparison.OrdinalIgnoreCase) ? "bottom" : "top";
        _peek = new SettingsStepper(0, 24, _working.peek) { Suffix = " px" };
        _maxVisible = new SettingsStepper(8, 24, _working.maxVisible);
        _startWithWindows = new SettingsToggle { Checked = DockStartup.IsEnabled(), AccessibleName = "Start with Windows" };

        _edge.Changed += delegate { _working.edge = _edge.Value; SavePreference(); };
        _peek.Changed += delegate { _working.peek = _peek.Value; SavePreference(); };
        _maxVisible.Changed += delegate
        {
            _working.maxVisible = _maxVisible.Value;
            SavePreference();
            _appsBrowse.ReloadGrid();
        };
        _startWithWindows.CheckedChanged += delegate
        {
            if (_syncStartup) return;
            try { DockStartup.SetEnabled(_startWithWindows.Checked); }
            catch { }
            bool actual = DockStartup.IsEnabled();
            _working.startWithWindows = actual;
            if (actual != _startWithWindows.Checked)
            {
                _syncStartup = true;
                _startWithWindows.Checked = actual;
                _syncStartup = false;
                SetStatus("Could not change the Windows startup setting", true);
                return;
            }
            SavePreference();
        };

        AddRow(2, _dockRows, "Screen edge", "Choose where JumpDock appears on the primary monitor.", _edge);
        AddRow(2, _dockRows, "Apps on the dock", "Additional apps stay in Overflow in the Apps library.", _maxVisible);
        AddRow(2, _dockRows, "Hidden dock peek", "How much of the dock remains visible at the screen edge.", _peek);
        AddRow(2, _dockRows, "Start with Windows", "Open JumpDock automatically when you sign in.", _startWithWindows);

        _hubList = new ListBox
        {
            BackColor = SettingsUi.Surface,
            ForeColor = SettingsUi.Text,
            BorderStyle = BorderStyle.None,
            IntegralHeight = false,
            DrawMode = DrawMode.OwnerDrawFixed,
            ItemHeight = 56,
            AccessibleName = "Chrome links"
        };
        SettingsUi.DarkScroll(_hubList);
        _hubList.DrawItem += DrawHub;
        _hubList.SelectedIndexChanged += delegate
        {
            int i = _hubList.SelectedIndex;
            if (i >= 0 && i < _hubShown.Count)
            {
                _editingHub = _hubShown[i];
                _hubTitle.Box.Text = _editingHub.title ?? "";
                _hubUrl.Box.Text = _editingHub.url ?? "";
                _hubMessage = "";
                UpdateHubButtons();
            }
        };
        _hubTitle = new SettingsInput("Link title", false);
        _hubUrl = new SettingsInput("https://example.com", false);
        _hubAdd = new SettingsButton("Add link") { Primary = true };
        _hubRemove = new SettingsButton("Remove");
        _hubNew = new SettingsButton("New link") { Quiet = true };
        _hubAdd.Click += delegate { HubSave(); };
        _hubRemove.Click += delegate { HubRemove(); };
        _hubNew.Click += delegate { ClearHubEditor(); _hubTitle.Box.Focus(); };
        _pages[3].Controls.Add(_hubList);
        _pages[3].Controls.Add(_hubTitle);
        _pages[3].Controls.Add(_hubUrl);
        _pages[3].Controls.Add(_hubAdd);
        _pages[3].Controls.Add(_hubRemove);
        _pages[3].Controls.Add(_hubNew);
        _pages[3].Paint += PaintChrome;
        RefreshHubList();

        _addCatalog = new SettingsButton("Add from catalog");
        _addFile = new SettingsButton("Add app file…");
        _undo = new SettingsButton("Undo") { Quiet = true, Enabled = false };
        _done = new SettingsButton("Done") { Primary = true };
        _addCatalog.Click += delegate { PinAddCatalog(); };
        _addFile.Click += delegate { PinAddFile(); };
        _undo.Click += delegate { _appsBrowse.Undo(); };
        _done.Click += delegate { Finish(); };
        _refreshDock = new SettingsButton("Refresh dock") { Quiet = true };
        _restart = new SettingsButton("Restart JumpDock");
        _exitApp = new SettingsButton("Exit") { Quiet = true };
        _refreshDock.Click += delegate
        {
            if (_host != null) _host.ReloadFromDisk();
            _appsBrowse.RefreshCatalog();
            SetStatus("Dock refreshed", false);
        };
        _restart.Click += delegate
        {
            Finish();
            if (_host != null) _host.Relaunch();
        };
        _exitApp.Click += delegate
        {
            Finish();
            if (_host != null) _host.Close();
        };
        _footer.Controls.Add(_refreshDock);
        _footer.Controls.Add(_restart);
        _footer.Controls.Add(_exitApp);
        _footer.Controls.Add(_addCatalog);
        _footer.Controls.Add(_addFile);
        _footer.Controls.Add(_undo);
        _footer.Controls.Add(_done);

        Controls.Add(_content);
        Controls.Add(_nav);
        Controls.Add(_header);
        Controls.Add(_footer);
        Result = Clone(_working);

        Load += delegate
        {
            Relayout();
            ShowPage(_openApps ? 0 : 1);
        };
        Shown += delegate
        {
            Relayout();
            PlaceUnderDock();
            if (_openApps) _appsBrowse.FocusSearch();
            _appsBrowse.RefreshCatalog();
            StartOpenAnimation();
        };
        Resize += delegate { Relayout(); };
        Activated += delegate
        {
            if (_shownOnce) _appsBrowse.RefreshCatalog();
            _shownOnce = true;
        };
    }

    private bool _shownOnce;
    private bool _syncStartup;

    // Open animation: fade + short slide out from the dock edge.
    private System.Windows.Forms.Timer _openAnim;
    private int _animStart;
    private Point _animFinal;
    private int _animDip;
    private bool _animUserMoved;

    private int P(int v) { return SettingsUi.Px(this, v); }

    private static SettingsChoice NumberChoice(int[] values, int current)
    {
        var list = new List<int>(values);
        if (!list.Contains(current))
        {
            list.Add(current);
            list.Sort();
        }
        string[] s = new string[list.Count];
        for (int i = 0; i < list.Count; i++) s[i] = list[i].ToString();
        var c = new SettingsChoice(s, null);
        c.Value = current.ToString();
        return c;
    }

    private void AddRow(int page, List<SettingRow> rows, string title, string description, Control control)
    {
        control.AccessibleName = title;
        var row = new SettingRow(title, description, control);
        rows.Add(row);
        _pages[page].Controls.Add(row);
    }

    private void DragWindow(object sender, MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left) return;
        _animUserMoved = true;
        ReleaseCapture();
        SendMessage(Handle, 0xA1, new IntPtr(2), IntPtr.Zero);
    }

    /// <summary>Quick fade + slide away from the dock edge so opening feels snappy.</summary>
    private void StartOpenAnimation()
    {
        if (!IsHandleCreated || IsDisposed)
            return;
        _animFinal = Location;
        // Slide out from whichever edge the dock sits on.
        bool bottomDock = string.Equals(_working.edge, "bottom", StringComparison.OrdinalIgnoreCase);
        _animDip = P(MoreAppsTheme.OpenSlideDip);
        if (!bottomDock)
            _animDip = -_animDip;
        Location = new Point(_animFinal.X, _animFinal.Y + _animDip);
        Opacity = 0.0;
        _animStart = Environment.TickCount;
        _openAnim = new System.Windows.Forms.Timer { Interval = 10 };
        _openAnim.Tick += delegate { OpenAnimTick(); };
        _openAnim.Start();
    }

    private void OpenAnimTick()
    {
        if (_openAnim == null || IsDisposed)
            return;
        double t = (Environment.TickCount - _animStart) / (double)MoreAppsTheme.OpenAnimMs;
        if (t >= 1.0)
        {
            StopOpenAnimation();
            Location = _animFinal;
            Opacity = 1.0;
            return;
        }
        double e = MoreAppsTheme.Ease(t);
        Opacity = e;
        if (!_animUserMoved)
        {
            int y = _animFinal.Y + (int)Math.Round(_animDip * (1.0 - e));
            Location = new Point(_animFinal.X, y);
        }
    }

    private void StopOpenAnimation()
    {
        if (_openAnim != null)
        {
            _openAnim.Stop();
            _openAnim.Dispose();
            _openAnim = null;
        }
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        StopOpenAnimation();
        base.OnFormClosed(e);
    }

    private bool SaveNow()
    {
        try
        {
            DockConfigStore.Save(_working, _configPath);
            _changed = true;
            Result = Clone(_working);
            if (_host != null) _host.RefreshPins();
            SetStatus("Changes are saved automatically", false);
            return true;
        }
        catch (Exception ex)
        {
            SetStatus("Could not save changes: " + ex.Message, true);
            return false;
        }
    }

    /// <summary>
    /// Pin/library edits mutate _working only; they are written once when the
    /// form closes (Finish → DialogResult.OK). Avoids a config save + full
    /// dock rebuild on every drag, drop, or remove click.
    /// </summary>
    private bool StageChanges()
    {
        _changed = true;
        SetStatus("Unsaved dock changes — Done applies them", false);
        return true;
    }

    private void SavePreference()
    {
        SaveNow();
    }

    private void SetStatus(string text, bool error)
    {
        _status = text;
        _statusError = error;
        if (_footer != null) _footer.Invalidate();
    }

    private void Finish()
    {
        if (_statusError && !SaveNow()) return;
        if (_changed)
        {
            Result = Clone(_working);
            DialogResult = DialogResult.OK;
        }
        else
            DialogResult = DialogResult.Cancel;
        Close();
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == Keys.Escape)
        {
            Finish();
            return true;
        }
        if (keyData == (Keys.Control | Keys.F))
        {
            ShowPage(0);
            _appsBrowse.FocusSearch();
            return true;
        }
        if (keyData == Keys.Enter && _page == 3 && (_hubTitle.Box.Focused || _hubUrl.Box.Focused))
        {
            HubSave();
            return true;
        }
        if (keyData == (Keys.Control | Keys.Z) && _page == 0 && !(ActiveControl is TextBox) &&
            !_appsBrowse.ContainsFocusText())
        {
            _appsBrowse.Undo();
            return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    protected override void WndProc(ref Message m)
    {
        base.WndProc(ref m);
        if (m.Msg == 0x02E0 && IsHandleCreated && !IsDisposed)
        {
            _sized = false;
            BeginInvoke(new Action(Relayout));
        }
    }

    private Rectangle TargetWork()
    {
        return _host != null && _host.IsHandleCreated
            ? Screen.FromControl(_host).WorkingArea
            : Screen.PrimaryScreen.WorkingArea;
    }

    private int DockClearance()
    {
        int clear = P(PopupPlacement.DefaultDockClearDip);
        if (_host != null && _host.IsHandleCreated)
        {
            Rectangle work = TargetWork();
            if (_host.Top > -10000)
            {
                if (string.Equals(_working.edge, "bottom", StringComparison.OrdinalIgnoreCase))
                    clear = Math.Max(clear, work.Bottom - _host.Top + P(8));
                else
                    clear = Math.Max(clear, _host.Bottom - work.Top + P(8));
            }
        }
        return clear;
    }

    private void PlaceUnderDock()
    {
        Rectangle work = TargetWork();
        int clear = DockClearance();
        if (string.Equals(_working.edge, "bottom", StringComparison.OrdinalIgnoreCase))
        {
            int x = work.Left + Math.Max(0, (work.Width - Width) / 2);
            int y = Math.Max(work.Top, work.Bottom - clear - Height);
            Location = new Point(x, y);
        }
        else
            Location = PopupPlacement.PlaceUnderDock(Size, work, clear);
    }

    internal void DropOnActualDock(SettingsDrag drag, int index)
    {
        _appsBrowse.DropFromActualDock(drag, index);
    }

    private void ShowPage(int index)
    {
        if (index < 0 || index > 3) return;
        _page = index;
        for (int i = 0; i < 4; i++)
        {
            _pages[i].Visible = i == index;
            _navButtons[i].Selected = i == index;
            _navButtons[i].Invalidate();
        }
        _addCatalog.Visible = index == 0;
        _addFile.Visible = index == 0;
        _undo.Visible = index == 0;
        _refreshDock.Visible = index == 0;
        _restart.Visible = index == 0;
        _exitApp.Visible = index == 0;
        Relayout();
        if (index == 0) _appsBrowse.ReloadGrid();
        _header.Invalidate();
        UpdateFooter();
    }

    private void Relayout()
    {
        if (_layoutBusy || _footer == null) return;
        _layoutBusy = true;
        try
        {
            if (!_sized)
            {
                Rectangle work = TargetWork();
                int clear = DockClearance();
                int w = Math.Min(P(1180), work.Width - P(32));
                int h = Math.Min(P(760), work.Height - clear - P(16));
                w = Math.Max(P(320), w);
                h = Math.Max(P(300), h);
                MinimumSize = new Size(Math.Min(P(760), w), Math.Min(P(480), h));
                _sized = true;
                ClientSize = new Size(w, h);
                PlaceUnderDock();
            }

            int headerH = P(76);
            int footH = P(60);
            int navW = ClientSize.Width < P(900) ? P(154) : P(190);
            _header.SetBounds(0, 0, ClientSize.Width, headerH);
            _footer.SetBounds(0, ClientSize.Height - footH, ClientSize.Width, footH);
            _nav.SetBounds(0, 0, navW, ClientSize.Height - footH);
            _header.SetBounds(navW, 0, ClientSize.Width - navW, headerH);
            _content.SetBounds(navW, headerH, Math.Max(40, ClientSize.Width - navW),
                Math.Max(40, ClientSize.Height - headerH - footH));

            _close.SetBounds(_header.Width - P(12) - P(60), P(8), P(60), P(60));
            for (int i = 0; i < 4; i++)
            {
                _navButtons[i].SetBounds(P(12), P(80) + i * P(50), navW - P(24), P(42));
                _pages[i].SetBounds(0, 0, _content.Width, _content.Height);
            }

            _appsBrowse.SetBounds(0, 0, _pages[0].ClientSize.Width, _pages[0].ClientSize.Height);
            LayoutRows(_pages[1], _appearanceRows);
            LayoutRows(_pages[2], _dockRows);
            LayoutChromePage();
            LayoutFooter();

            if (Width >= 8 && Height >= 8)
            {
                using (var path = DockForm.RoundPath(new Rectangle(0, 0, Width, Height), P(14)))
                {
                    var old = Region;
                    Region = new Region(path);
                    if (old != null) old.Dispose();
                }
            }
            Invalidate(true);
        }
        finally { _layoutBusy = false; }
    }

    private void LayoutRows(SettingsPanel page, List<SettingRow> rows)
    {
        int scroll = -page.AutoScrollPosition.Y;
        page.AutoScrollPosition = Point.Empty;
        int pad = P(24);
        int w = Math.Max(P(200), page.ClientSize.Width - pad * 2);
        int y = P(4);
        foreach (SettingRow row in rows)
        {
            bool stacked = w < P(700);
            int h = stacked ? P(126) : P(88);
            row.SetBounds(pad, y, w, h);
            row.Arrange(stacked);
            y += h + P(10);
        }
        page.AutoScrollMinSize = new Size(0, y + P(12));
        page.AutoScrollPosition = new Point(0, scroll);
    }

    private void LayoutChromePage()
    {
        SettingsPanel page = _pages[3];
        int pad = P(24);
        int w = Math.Max(P(200), page.Width - pad * 2);
        int editorH = P(154);
        int listH = Math.Max(P(80), page.Height - editorH - P(36));
        _hubList.Font = SettingsUi.Font(this, 10.5f, false);
        _hubList.ItemHeight = P(56);
        _hubList.SetBounds(pad, P(4), w, listH);
        _chromeEditorY = P(4) + listH + P(16);
        int y = _chromeEditorY + P(30);
        int titleW = (w - P(10)) * 2 / 5;
        _hubTitle.SetBounds(pad, y, titleW, P(40));
        _hubUrl.SetBounds(pad + titleW + P(10), y, w - titleW - P(10), P(40));
        _hubTitle.Arrange();
        _hubUrl.Arrange();
        y += P(50);
        _hubAdd.SetBounds(pad, y, P(112), P(38));
        _hubRemove.SetBounds(pad + P(120), y, P(96), P(38));
        _hubNew.SetBounds(pad + P(224), y, P(100), P(38));
        page.Invalidate();
    }

    private void LayoutFooter()
    {
        int pad = P(16);
        int h = P(38);
        int y = (_footer.Height - h) / 2;
        int x = pad;
        if (_page == 0)
        {
            _refreshDock.SetBounds(x, y, P(112), h);
            x = _refreshDock.Right + P(6);
            _restart.SetBounds(x, y, P(128), h);
            x = _restart.Right + P(6);
            _exitApp.SetBounds(x, y, P(64), h);
            x = _exitApp.Right + P(10);
        }
        _addCatalog.SetBounds(x, y, P(148), h);
        _addFile.SetBounds(_addCatalog.Right + P(8), y, P(132), h);
        _done.SetBounds(_footer.Width - pad - P(100), y, P(100), h);
        _undo.SetBounds(_done.Left - P(8) - P(76), y, P(76), h);
    }

    private void UpdateFooter()
    {
        if (_undo != null) _undo.Enabled = _appsBrowse.CanUndo;
        _footer.Invalidate();
    }

    private void PaintNav(object sender, PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        int s = P(28);
        Rectangle logo = new Rectangle(P(22), P(24), s, s);
        SettingsUi.Box(g, logo, SettingsUi.Mix(SettingsUi.Raised, SettingsUi.Accent, .2f), Color.Empty, P(7));
        Rectangle inner = logo;
        inner.Inflate(-P(6), -P(6));
        SettingsUi.Glyph(g, "apps", inner, SettingsUi.Accent);
        SettingsUi.Label(g, "JumpDock", SettingsUi.Font(this, 12f, true),
            new Rectangle(P(60), P(20), _nav.Width - P(68), P(36)), SettingsUi.Text, false);
        SettingsUi.Label(g, "Primary monitor", SettingsUi.Font(this, 9f, false),
            new Rectangle(P(24), _nav.Height - P(42), _nav.Width - P(36), P(24)), SettingsUi.Muted, false);
    }

    private void PaintHeader(object sender, PaintEventArgs e)
    {
        string[] titles = new string[] { "Apps", "Appearance", "Dock", "Chrome" };
        string[] subs = new string[]
        {
            _firstRunHint ? "Starter apps are pinned. Drag apps from Installed or External to your dock." :
                "Drag apps from Installed or External onto your dock. Drag them back to remove.",
            "Customize the size and color of JumpDock.",
            "Choose where your dock appears and how it behaves.",
            "Manage the links in Chrome's jump menu."
        };
        int w = Math.Max(1, _header.Width - P(100));
        SettingsUi.Label(e.Graphics, titles[_page], SettingsUi.Font(this, 16f, true),
            new Rectangle(P(24), P(12), w, P(32)), SettingsUi.Text, false);
        SettingsUi.Label(e.Graphics, subs[_page], SettingsUi.Font(this, 10f, false),
            new Rectangle(P(24), P(45), w, P(22)), SettingsUi.Muted, false);
    }

    private void PaintFooter(object sender, PaintEventArgs e)
    {
        int left = _page == 0 ? _addFile.Right + P(16) : P(20);
        int right = (_page == 0 ? _undo.Left : _done.Left) - P(16);
        if (_page == 0 && left >= right)
            left = Math.Max(P(20), right - P(80));
        TextRenderer.DrawText(e.Graphics, _status, SettingsUi.Font(this, 9f, false),
            new Rectangle(left, 0, Math.Max(1, right - left), _footer.Height),
            _statusError ? SettingsUi.Danger : SettingsUi.Muted,
            TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis |
            TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
        using (var p = new Pen(SettingsUi.Border))
            e.Graphics.DrawLine(p, 0, 0, _footer.Width, 0);
    }

    private void PinAddCatalog()
    {
        var exclude = new List<string>();
        if (_working.items != null)
            foreach (DockItem item in _working.items)
                if (item != null && !string.IsNullOrEmpty(item.name))
                    exclude.Add(item.name);
        using (var dlg = new CatalogPickForm(exclude))
        {
            if (dlg.ShowDialog(this) != DialogResult.OK) return;
            _appsBrowse.AddCatalogPins(dlg.Selected);
        }
    }

    private void PinAddFile()
    {
        using (var ofd = new OpenFileDialog())
        {
            ofd.Filter = "Apps (*.exe;*.lnk)|*.exe;*.lnk|All files (*.*)|*.*";
            ofd.Title = "Add app to dock";
            ofd.CheckFileExists = true;
            ofd.Multiselect = true;
            if (ofd.ShowDialog(this) != DialogResult.OK) return;
            int visible = Math.Min(DockPinEditor.Capacity(_working), _working.items.Count);
            _appsBrowse.AddFiles(ofd.FileNames, visible);
        }
    }

    private void RefreshHubList()
    {
        _hubList.Items.Clear();
        _hubShown.Clear();
        if (_working.hubPins != null)
        {
            foreach (HubPin p in _working.hubPins)
            {
                if (p == null) continue;
                _hubShown.Add(p);
                _hubList.Items.Add(p);
            }
        }
        UpdateHubButtons();
        _pages[3].Invalidate();
    }

    private void DrawHub(object sender, DrawItemEventArgs e)
    {
        if (e.Index < 0 || e.Index >= _hubShown.Count) return;
        HubPin p = _hubShown[e.Index];
        bool sel = (e.State & DrawItemState.Selected) != 0;
        using (var b = new SolidBrush(SettingsUi.Surface))
            e.Graphics.FillRectangle(b, e.Bounds);
        Rectangle r = e.Bounds;
        r.Inflate(-P(4), -P(3));
        if (sel)
            SettingsUi.Box(e.Graphics, r, SettingsUi.Mix(SettingsUi.Raised, SettingsUi.Accent, .2f), Color.Empty, P(8));
        Rectangle title = new Rectangle(r.X + P(12), r.Y + P(4), r.Width - P(24), P(23));
        Rectangle url = new Rectangle(r.X + P(12), r.Y + P(26), r.Width - P(24), P(20));
        SettingsUi.Label(e.Graphics, string.IsNullOrEmpty(p.title) ? "(untitled)" : p.title,
            SettingsUi.Font(this, 10.5f, true), title, SettingsUi.Text, false);
        SettingsUi.Label(e.Graphics, p.url ?? "", SettingsUi.Font(this, 9f, false), url, SettingsUi.Muted, false);
    }

    private void PaintChrome(object sender, PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        int pad = P(24);
        if (_hubShown.Count == 0)
        {
            Rectangle r = _hubList.Bounds;
            SettingsUi.Box(g, r, SettingsUi.Surface, Color.Empty, P(10));
            SettingsUi.Label(g, "No Chrome links yet. Add one below.", SettingsUi.Font(this, 10.5f, false),
                r, SettingsUi.Muted, true);
        }
        SettingsUi.Label(g, _editingHub == null ? "Add a link" : "Edit selected link",
            SettingsUi.Font(this, 10.5f, true),
            new Rectangle(pad, _chromeEditorY, Math.Max(1, _pages[3].Width - pad * 2), P(24)), SettingsUi.Text, false);
        if (!string.IsNullOrEmpty(_hubMessage))
        {
            int x = _hubNew.Right + P(12);
            SettingsUi.Label(g, _hubMessage, SettingsUi.Font(this, 9.5f, false),
                new Rectangle(x, _hubNew.Top, Math.Max(1, _pages[3].Width - pad - x), _hubNew.Height),
                SettingsUi.Danger, false);
        }
    }

    private void HubSave()
    {
        string title = (_hubTitle.Box.Text ?? "").Trim();
        string url = (_hubUrl.Box.Text ?? "").Trim();
        if (title.Length == 0 || url.Length == 0)
        {
            _hubMessage = "Enter a title and a URL.";
            _pages[3].Invalidate();
            return;
        }
        if (url.IndexOf("://", StringComparison.Ordinal) < 0)
            url = "https://" + url;
        Uri parsed;
        if (!Uri.TryCreate(url, UriKind.Absolute, out parsed) ||
            (parsed.Scheme != Uri.UriSchemeHttp && parsed.Scheme != Uri.UriSchemeHttps))
        {
            _hubMessage = "Enter a valid web address.";
            _pages[3].Invalidate();
            return;
        }
        if (_working.hubPins == null) _working.hubPins = new List<HubPin>();
        List<HubPin> before = CloneHubs(_working.hubPins);
        if (_editingHub != null)
        {
            _editingHub.title = title;
            _editingHub.url = url;
        }
        else
            _working.hubPins.Add(new HubPin { list = "Chrome", title = title, url = url });
        if (!SaveNow())
        {
            _working.hubPins = before;
            ClearHubEditor();
            RefreshHubList();
            return;
        }
        ClearHubEditor();
        RefreshHubList();
    }

    private void HubRemove()
    {
        if (_editingHub == null || _working.hubPins == null) return;
        List<HubPin> before = CloneHubs(_working.hubPins);
        _working.hubPins.Remove(_editingHub);
        if (!SaveNow()) _working.hubPins = before;
        ClearHubEditor();
        RefreshHubList();
    }

    private void ClearHubEditor()
    {
        _editingHub = null;
        _hubList.ClearSelected();
        _hubTitle.Box.Text = "";
        _hubUrl.Box.Text = "";
        _hubMessage = "";
        UpdateHubButtons();
    }

    private void UpdateHubButtons()
    {
        if (_hubAdd == null) return;
        _hubAdd.Text = _editingHub == null ? "Add link" : "Save link";
        _hubRemove.Enabled = _editingHub != null;
        _hubNew.Visible = _editingHub != null;
        _hubList.Visible = _hubShown.Count > 0;
        _pages[3].Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        using (var path = DockForm.RoundPath(new Rectangle(0, 0, Width - 1, Height - 1), P(14)))
        using (var pen = new Pen(SettingsUi.Border, 1f))
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            e.Graphics.DrawPath(pen, path);
        }
    }

    private static DockConfig Clone(DockConfig src)
    {
        var cfg = new DockConfig();
        cfg.edge = src.edge;
        cfg.iconSize = src.iconSize;
        cfg.moreIconSize = src.moreIconSize;
        cfg.accent = src.accent;
        cfg.peek = src.peek;
        cfg.menuScale = src.menuScale;
        cfg.maxVisible = src.maxVisible;
        cfg.monitor = src.monitor;
        cfg.startWithWindows = src.startWithWindows;
        cfg.setupComplete = src.setupComplete;
        cfg.items = DockPinEditor.CopyAll(src.items);
        cfg.libraryItems = DockPinEditor.CopyAll(src.libraryItems);
        cfg.hubPins = CloneHubs(src.hubPins);
        return cfg;
    }

    private static List<HubPin> CloneHubs(List<HubPin> src)
    {
        var list = new List<HubPin>();
        if (src == null) return list;
        foreach (HubPin p in src)
            if (p != null)
                list.Add(new HubPin { list = p.list, title = p.title, url = p.url });
        return list;
    }

    private sealed class SettingRow : SettingsPanel
    {
        private readonly string _title;
        private readonly string _description;
        private readonly Control _control;
        private bool _stacked;

        public SettingRow(string title, string description, Control control)
        {
            _title = title;
            _description = description;
            _control = control;
            BackColor = SettingsUi.Surface;
            Controls.Add(control);
        }

        public void Arrange(bool stacked)
        {
            _stacked = stacked;
            int pad = SettingsUi.Px(this, 18);
            int h = SettingsUi.Px(this, 40);
            if (stacked)
            {
                int w = Width - pad * 2;
                if (_control is SettingsStepper || _control is SettingsToggle)
                    w = Math.Min(w, SettingsUi.Px(this, 150));
                _control.SetBounds(pad, SettingsUi.Px(this, 72), Math.Max(1, w), h);
            }
            else
            {
                int w = Math.Min(SettingsUi.Px(this, 420), (int)(Width * .52));
                if (_control is SettingsStepper)
                    w = SettingsUi.Px(this, 150);
                else if (_control is SettingsToggle)
                    w = SettingsUi.Px(this, 90);
                _control.SetBounds(Width - pad - w, (Height - h) / 2, w, h);
            }
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(SettingsUi.ParentColor(this));
            SettingsUi.Box(g, new Rectangle(0, 0, Width - 1, Height - 1), SettingsUi.Surface, Color.Empty,
                SettingsUi.Px(this, 10));
            int pad = SettingsUi.Px(this, 18);
            int w = _stacked ? Width - pad * 2 : _control.Left - pad - SettingsUi.Px(this, 16);
            int y = _stacked ? SettingsUi.Px(this, 14) : (Height - SettingsUi.Px(this, 48)) / 2;
            SettingsUi.Label(g, _title, SettingsUi.Font(this, 11f, true),
                new Rectangle(pad, y, Math.Max(1, w), SettingsUi.Px(this, 24)), SettingsUi.Text, false);
            SettingsUi.Label(g, _description, SettingsUi.Font(this, 9.5f, false),
                new Rectangle(pad, y + SettingsUi.Px(this, 25), Math.Max(1, w), SettingsUi.Px(this, 22)),
                SettingsUi.Muted, false);
        }
    }
}
