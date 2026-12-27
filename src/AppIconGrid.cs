// JumpDock — icon grid for the app library.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

public sealed class AppGridItem
{
    public CatalogApp App;
    public string Caption;
    /// <summary>Optional muted line under the caption (e.g. jump cue).</summary>
    public string Subcaption;
    public bool ShowPin;
    public bool Pinned;
    public bool Checked;
    public bool SelectMode;
    /// <summary>Non-clickable section header row spanning the grid width.</summary>
    public bool IsSection;
}

public sealed class AppIconGrid : Control
{
    public event EventHandler<AppGridItem> ItemClick;
    public event EventHandler<AppGridItem> PinClick;
    public event EventHandler<AppGridItem> CheckChanged;
    internal event Action<AppGridItem, Point> ContextRequested;
    internal event Action<SettingsDrag> DockItemDropped;
    internal event Action<string[]> FilesDropped;

    private readonly List<AppGridItem> _items = new List<AppGridItem>();
    private readonly List<Rectangle> _cells = new List<Rectangle>();
    private readonly ToolTip _tip = new ToolTip();
    private readonly Timer _autoScroll = new Timer { Interval = 60 };
    private int _hot = -1;
    private int _scrollY;
    private int _maxScroll;
    private int _cellW;
    private int _cellH;
    private int _cols = 4;
    private int _iconSize = 64;
    private Color _accent = SettingsUi.Accent;
    private AppGridItem _pressed;
    private Point _pressPt;
    private bool _dragged;
    private bool _dropHot;
    private bool _thumbDrag;
    private int _thumbOffset;

    public Color AccentColor
    {
        get { return _accent; }
        set { _accent = value.IsEmpty ? SettingsUi.Accent : value; Invalidate(); }
    }

    public int IconSize
    {
        get { return _iconSize; }
        set
        {
            int next = value < 32 ? 32 : (value > 128 ? 128 : value);
            if (_iconSize == next) return;
            _iconSize = next;
            LayoutCells();
            Invalidate();
        }
    }

    public AppIconGrid()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        BackColor = SettingsUi.Bg;
        DoubleBuffered = true;
        AllowDrop = true;
        _tip.InitialDelay = 500;
        _autoScroll.Tick += delegate
        {
            Point p = PointToClient(Cursor.Position);
            if (!ClientRectangle.Contains(p)) return;
            int edge = Dip(36);
            if (p.Y < edge) ScrollTo(_scrollY - Dip(16));
            else if (p.Y > Height - edge) ScrollTo(_scrollY + Dip(16));
        };
    }

    public void SetItems(IList<AppGridItem> items)
    {
        SetItems(items, false);
    }

    public void SetItems(IList<AppGridItem> items, bool preserveScroll)
    {
        _items.Clear();
        if (items != null)
            foreach (AppGridItem item in items)
                if (item != null) _items.Add(item);
        if (!preserveScroll) _scrollY = 0;
        _hot = -1;
        _tip.SetToolTip(this, "");
        LayoutCells();
        Invalidate();
    }

    public IList<AppGridItem> GetItems() { return _items; }

    private int Dip(int px) { return SettingsUi.Px(this, px); }

    private void LayoutCells()
    {
        _cells.Clear();
        int pad = Dip(2);
        int gap = Dip(10);
        int icon = Dip(_iconSize);
        int headerH = Dip(28);
        int desired = Math.Max(icon + Dip(40), Dip(112));
        int inner = Math.Max(1, Width - pad * 2 - Dip(14));
        _cols = Math.Max(1, (inner + gap) / (desired + gap));
        _cellW = Math.Max(1, (inner - gap * (_cols - 1)) / _cols);
        _cellH = icon + Dip(58);

        int y = pad;
        int col = 0;
        int bottom = pad;
        for (int i = 0; i < _items.Count; i++)
        {
            AppGridItem item = _items[i];
            if (item.IsSection)
            {
                if (col > 0) { y += _cellH + gap; col = 0; }
                if (i > 0) y += Dip(8);
                _cells.Add(new Rectangle(pad, y, inner, headerH));
                y += headerH + Dip(4);
                bottom = y;
                continue;
            }
            int cx = pad + col * (_cellW + gap);
            _cells.Add(new Rectangle(cx, y, _cellW, _cellH));
            bottom = y + _cellH;
            col++;
            if (col >= _cols)
            {
                col = 0;
                y += _cellH + gap;
            }
        }
        _maxScroll = Math.Max(0, bottom + Dip(8) - Height);
        if (_scrollY > _maxScroll) _scrollY = _maxScroll;
        if (_scrollY < 0) _scrollY = 0;
        for (int i = 0; i < _cells.Count; i++)
        {
            Rectangle r = _cells[i];
            r.Offset(0, -_scrollY);
            _cells[i] = r;
        }
    }

    private void ScrollTo(int value)
    {
        value = Math.Max(0, Math.Min(_maxScroll, value));
        if (value == _scrollY) return;
        _scrollY = value;
        _hot = -1;
        LayoutCells();
        Invalidate();
    }

    private Rectangle Thumb()
    {
        if (_maxScroll <= 0 || Height <= 0) return Rectangle.Empty;
        int h = Math.Max(Dip(32), Height * Height / (Height + _maxScroll));
        h = Math.Min(h, Height);
        int y = (Height - h) * _scrollY / _maxScroll;
        return new Rectangle(Width - Dip(8), y, Dip(6), h);
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        LayoutCells();
        Invalidate();
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        ScrollTo(_scrollY - e.Delta * Dip(80) / 120);
        HandledMouseEventArgs handled = e as HandledMouseEventArgs;
        if (handled != null) handled.Handled = true;
        base.OnMouseWheel(e);
    }

    protected override void OnMouseEnter(EventArgs e)
    {
        base.OnMouseEnter(e);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        _dragged = false;
        _pressed = null;
        if (e.Button != MouseButtons.Left) return;
        Rectangle thumb = Thumb();
        if (!thumb.IsEmpty && e.X >= Width - Dip(14))
        {
            if (e.Y >= thumb.Top && e.Y <= thumb.Bottom)
            {
                _thumbDrag = true;
                _thumbOffset = e.Y - thumb.Top;
                Capture = true;
            }
            else
                ScrollTo(_scrollY + (e.Y < thumb.Top ? -Height : Height));
            return;
        }
        int idx = Hit(e.Location);
        if (idx >= 0)
        {
            _pressPt = e.Location;
            if (!PinRect(_cells[idx]).Contains(e.Location))
                _pressed = _items[idx];
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (_thumbDrag)
        {
            Rectangle t = Thumb();
            int range = Height - t.Height;
            if (range > 0)
                ScrollTo((e.Y - _thumbOffset) * _maxScroll / range);
            return;
        }
        if (_pressed != null && (e.Button & MouseButtons.Left) != 0 && SettingsDrag.Threshold(_pressPt, e.Location))
        {
            AppGridItem item = _pressed;
            _pressed = null;
            _dragged = true;
            _tip.Hide(this);
            if (item.App != null)
            {
                SettingsDrag.Start(this, new SettingsDrag
                {
                    App = item.App,
                    Item = new DockItem { name = item.App.DisplayName, lnk = item.App.LnkOrExe, icon = item.App.IconPath },
                    FromDock = false
                });
            }
            _dropHot = false;
            _autoScroll.Stop();
            Invalidate();
            return;
        }
        int idx = Hit(e.Location);
        if (idx != _hot)
        {
            _hot = idx;
            Cursor = idx >= 0 ? Cursors.Hand : Cursors.Default;
            if (idx >= 0)
            {
                AppGridItem item = _items[idx];
                string action = item.Pinned ? "Drag to Your dock to move it there." : "Drag to Your dock, or click + to add.";
                _tip.SetToolTip(this, item.Caption + "\nClick to open. " + action);
            }
            else
                _tip.SetToolTip(this, "");
            Invalidate();
        }
        base.OnMouseMove(e);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        _pressed = null;
        if (_thumbDrag)
        {
            _thumbDrag = false;
            Capture = false;
        }
        if (e.Button == MouseButtons.Right)
        {
            int idx = Hit(e.Location);
            if (idx >= 0 && ContextRequested != null)
                ContextRequested(_items[idx], e.Location);
        }
        base.OnMouseUp(e);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        _hot = -1;
        Cursor = Cursors.Default;
        Invalidate();
        base.OnMouseLeave(e);
    }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        if (_dragged) { _dragged = false; return; }
        int idx = Hit(e.Location);
        if (idx < 0 || idx >= _items.Count) return;
        var item = _items[idx];
        if (item == null || item.IsSection) return;
        var cell = _cells[idx];
        if (e.Button == MouseButtons.Left)
        {
            if ((item.ShowPin || item.SelectMode) && PinRect(cell).Contains(e.Location))
            {
                if (item.SelectMode)
                {
                    item.Checked = !item.Checked;
                    if (CheckChanged != null) CheckChanged(this, item);
                }
                else if (PinClick != null)
                    PinClick(this, item);
                Invalidate();
                return;
            }
            if (item.SelectMode)
            {
                item.Checked = !item.Checked;
                if (CheckChanged != null) CheckChanged(this, item);
                Invalidate();
                return;
            }
            if (ItemClick != null) ItemClick(this, item);
        }
        base.OnMouseClick(e);
    }

    private int Hit(Point p)
    {
        for (int i = 0; i < _cells.Count && i < _items.Count; i++)
            if (!_items[i].IsSection && _cells[i].Contains(p))
                return i;
        return -1;
    }

    private Rectangle PinRect(Rectangle cell)
    {
        int s = Dip(28);
        return new Rectangle(cell.Right - s - Dip(5), cell.Top + Dip(5), s, s);
    }

    protected override void OnDragEnter(DragEventArgs e)
    {
        OnDragOver(e);
        base.OnDragEnter(e);
    }

    protected override void OnDragOver(DragEventArgs e)
    {
        SettingsDrag d = SettingsDrag.Get(e);
        if (d != null && d.FromDock)
        {
            e.Effect = DragDropEffects.Move;
            _dropHot = true;
        }
        else if (e.Data != null && e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            e.Effect = DragDropEffects.Copy;
            _dropHot = true;
        }
        else
        {
            e.Effect = DragDropEffects.None;
            _dropHot = false;
        }
        if (_maxScroll > 0 && (d != null)) _autoScroll.Start();
        Invalidate();
        base.OnDragOver(e);
    }

    protected override void OnDragLeave(EventArgs e)
    {
        _dropHot = false;
        _autoScroll.Stop();
        Invalidate();
        base.OnDragLeave(e);
    }

    protected override void OnDragDrop(DragEventArgs e)
    {
        _dropHot = false;
        _autoScroll.Stop();
        SettingsDrag d = SettingsDrag.Get(e);
        if (d != null && d.FromDock)
        {
            if (DockItemDropped != null) DockItemDropped(d);
        }
        else if (e.Data != null && e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            string[] files = e.Data.GetData(DataFormats.FileDrop) as string[];
            if (files != null && FilesDropped != null) FilesDropped(files);
        }
        Invalidate();
        base.OnDragDrop(e);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(BackColor);
        for (int i = 0; i < _items.Count && i < _cells.Count; i++)
        {
            Rectangle cell = _cells[i];
            if (cell.Bottom < 0 || cell.Top > Height) continue;
            AppGridItem item = _items[i];
            if (item.IsSection)
            {
                SettingsUi.Label(g, item.Caption, SettingsUi.Font(this, 10f, true), cell, SettingsUi.Muted, false);
                continue;
            }
            bool hot = i == _hot;
            bool dragging = SettingsDrag.Current != null && SettingsDrag.Current.Item != null &&
                string.Equals(SettingsDrag.Current.Item.name, item.Caption, StringComparison.OrdinalIgnoreCase);
            Rectangle r = new Rectangle(cell.X, cell.Y, cell.Width - 1, cell.Height - 1);
            Color border = dragging ? _accent : (item.Pinned ? SettingsUi.Mix(SettingsUi.Border, _accent, .45f) : Color.Empty);
            SettingsUi.Box(g, r, hot ? SettingsUi.Hover : SettingsUi.Raised, border, Dip(10));

            int icon = Math.Min(Dip(_iconSize), Math.Max(8, cell.Width - Dip(16)));
            int ix = cell.X + (cell.Width - icon) / 2;
            int iy = cell.Y + Dip(12);
            if (item.App != null)
                SettingsUi.DrawIcon(g, item.App.DisplayName, item.App.IconPath, item.App.LnkOrExe, new Rectangle(ix, iy, icon, icon));

            string cap = item.Caption ?? "";
            string sub = item.Subcaption ?? "";
            int labelTop = iy + icon + Dip(6);
            Rectangle captionRect = new Rectangle(cell.X + Dip(6), labelTop, cell.Width - Dip(12), Dip(20));
            if (string.IsNullOrEmpty(sub))
            {
                captionRect.Height = Dip(36);
                TextRenderer.DrawText(g, cap, SettingsUi.Font(this, 9.5f, true), captionRect, SettingsUi.Text,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.Top | TextFormatFlags.WordBreak |
                    TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
            }
            else
                SettingsUi.Label(g, cap, SettingsUi.Font(this, 10f, true), captionRect, SettingsUi.Text, true);
            if (!string.IsNullOrEmpty(sub))
                SettingsUi.Label(g, sub, SettingsUi.Font(this, 8.5f, false),
                    new Rectangle(cell.X + Dip(6), labelTop + Dip(19), cell.Width - Dip(12), Dip(16)), SettingsUi.Muted, true);

            if (item.ShowPin || item.SelectMode)
            {
                Rectangle pr = PinRect(cell);
                if (hot || item.Pinned || item.SelectMode)
                {
                    using (var b = new SolidBrush(hot ? SettingsUi.Mix(SettingsUi.Hover, Color.White, .08f) : SettingsUi.Surface))
                        g.FillEllipse(b, pr);
                }
                int inset = Dip(7);
                Rectangle gr = new Rectangle(pr.X + inset, pr.Y + inset, pr.Width - inset * 2, pr.Height - inset * 2);
                SettingsUi.Glyph(g, "plus", gr, hot || item.Pinned ? _accent : SettingsUi.Muted);
            }
        }

        Rectangle thumb = Thumb();
        if (!thumb.IsEmpty)
            SettingsUi.Box(g, thumb, _thumbDrag ? SettingsUi.Muted : SettingsUi.Border, Color.Empty, Dip(3));

        if (_dropHot)
        {
            SettingsUi.Box(g, new Rectangle(1, 1, Width - 3, Height - 3), Color.Empty, _accent, Dip(10));
            SettingsDrag d = SettingsDrag.Current;
            if (d != null && d.FromDock)
            {
                int w = Math.Min(Width - Dip(20), Dip(340));
                Rectangle banner = new Rectangle((Width - w) / 2, Dip(12), w, Dip(42));
                SettingsUi.Box(g, banner, SettingsUi.Surface, _accent, Dip(10));
                SettingsUi.Label(g, "Drop to remove " + d.Item.name + " from dock",
                    SettingsUi.Font(this, 10f, true), banner, SettingsUi.Text, true);
            }
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _tip.Dispose();
            _autoScroll.Dispose();
        }
        base.Dispose(disposing);
    }
}
