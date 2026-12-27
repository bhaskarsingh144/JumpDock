using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

/// <summary>Editable representation of the visible dock inside Settings.</summary>
internal sealed class DockPreviewStrip : Control
{
    private DockConfig _cfg;
    private readonly List<Rectangle> _cells = new List<Rectangle>();
    private readonly ToolTip _tip = new ToolTip();
    private readonly Timer _scrollTimer = new Timer { Interval = 80 };
    private int _hot = -1;
    private int _pressed = -1;
    private Point _pressPt;
    private bool _dragged;
    private bool _dropHot;
    private int _insert = -1;
    private int _scroll;
    private int _maxScroll;
    private int _rows = 1;

    internal event Action<SettingsDrag, int> AppDropped;
    internal event Action<string[], int> FilesDropped;
    internal event Action<DockItem> RemoveRequested;
    internal event Action<DockItem, Point> ContextRequested;

    public DockPreviewStrip()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        BackColor = SettingsUi.Surface;
        AllowDrop = true;
        AccessibleName = "Your dock";
        _tip.InitialDelay = 500;
        _scrollTimer.Tick += delegate
        {
            Point p = PointToClient(Cursor.Position);
            if (p.X < Dip(30)) SetScroll(_scroll - Dip(30));
            else if (p.X > Width - Dip(30)) SetScroll(_scroll + Dip(30));
            _insert = InsertionAt(p);
            Invalidate();
        };
    }

    private int Dip(int v) { return SettingsUi.Px(this, v); }

    private int Count
    {
        get
        {
            if (_cfg == null || _cfg.items == null) return 0;
            return Math.Min(DockPinEditor.Capacity(_cfg), _cfg.items.Count);
        }
    }

    public void Bind(DockConfig cfg)
    {
        _cfg = cfg;
        _hot = -1;
        Arrange();
        Invalidate();
    }

    public int PreferredStripHeight(int width, bool compact)
    {
        int n = Count;
        int pad = Dip(12);
        int gap = Dip(8);
        int min = Dip(compact ? 54 : 62);
        int fit = Math.Max(1, (width - pad * 2 + gap) / (min + gap));
        _rows = n > fit && !compact ? 2 : 1;
        if (_rows == 2)
            return pad * 2 + Dip(compact ? 58 : 68) * 2 + gap;
        return pad * 2 + Dip(compact ? 64 : 80);
    }

    private void Arrange()
    {
        _cells.Clear();
        int n = Count;
        int pad = Dip(12);
        int gap = Dip(8);
        if (n == 0) { _scroll = 0; _maxScroll = 0; return; }
        int rows = Math.Max(1, _rows);
        int perRow = (n + rows - 1) / rows;
        int inner = Math.Max(1, Width - pad * 2);
        int w = (inner - gap * (perRow - 1)) / perRow;
        w = Math.Min(w, Dip(104));
        w = Math.Max(w, Dip(52));
        int h = (Height - pad * 2 - gap * (rows - 1)) / rows;
        h = Math.Max(1, h);

        int total = perRow * w + (perRow - 1) * gap;
        _maxScroll = Math.Max(0, total - inner);
        _scroll = Math.Max(0, Math.Min(_scroll, _maxScroll));
        int start = pad + (total < inner ? (inner - total) / 2 : 0) - _scroll;
        for (int i = 0; i < n; i++)
        {
            int row = i / perRow;
            int col = i % perRow;
            _cells.Add(new Rectangle(start + col * (w + gap), pad + row * (h + gap), w, h));
        }
    }

    private void SetScroll(int value)
    {
        _scroll = Math.Max(0, Math.Min(_maxScroll, value));
        Arrange();
        Invalidate();
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        Arrange();
        Invalidate();
    }

    private int Hit(Point p)
    {
        for (int i = 0; i < _cells.Count; i++)
            if (_cells[i].Contains(p)) return i;
        return -1;
    }

    private Rectangle RemoveRect(Rectangle r)
    {
        int s = Dip(22);
        return new Rectangle(r.Right - s - Dip(2), r.Y + Dip(2), s, s);
    }

    internal int InsertionAt(Point p)
    {
        if (_cells.Count == 0) return 0;
        int best = 0;
        long bestDist = long.MaxValue;
        for (int i = 0; i < _cells.Count; i++)
        {
            Rectangle r = _cells[i];
            int dy = p.Y < r.Top ? r.Top - p.Y : (p.Y > r.Bottom ? p.Y - r.Bottom : 0);
            int dx = p.X < r.Left ? r.Left - p.X : (p.X > r.Right ? p.X - r.Right : 0);
            long dist = (long)dx * dx + (long)dy * dy * 4;
            if (dist < bestDist)
            {
                bestDist = dist;
                best = i;
            }
        }
        Rectangle c = _cells[best];
        return p.X < c.Left + c.Width / 2 ? best : best + 1;
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        _dragged = false;
        _pressed = -1;
        if (e.Button == MouseButtons.Left)
        {
            _pressed = Hit(e.Location);
            _pressPt = e.Location;
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (_pressed >= 0 && _pressed < Count && (e.Button & MouseButtons.Left) != 0 &&
            SettingsDrag.Threshold(_pressPt, e.Location))
        {
            DockItem item = _cfg.items[_pressed];
            _pressed = -1;
            _dragged = true;
            _tip.Hide(this);
            SettingsDrag.Start(this, new SettingsDrag { Item = DockPinEditor.Copy(item), FromDock = true });
            ClearDrop();
            return;
        }
        int h = Hit(e.Location);
        if (h != _hot)
        {
            _hot = h;
            Cursor = h >= 0 ? Cursors.Hand : Cursors.Default;
            _tip.SetToolTip(this, h >= 0 ? _cfg.items[h].name + "\nDrag to rearrange, or drag into the app library to remove." : "");
            Invalidate();
        }
        base.OnMouseMove(e);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        int idx = Hit(e.Location);
        if (idx >= 0 && idx < Count)
        {
            if (e.Button == MouseButtons.Left && !_dragged && _pressed == idx &&
                RemoveRect(_cells[idx]).Contains(e.Location))
            {
                if (RemoveRequested != null) RemoveRequested(_cfg.items[idx]);
            }
            else if (e.Button == MouseButtons.Right && ContextRequested != null)
                ContextRequested(_cfg.items[idx], e.Location);
        }
        _pressed = -1;
        base.OnMouseUp(e);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        _hot = -1;
        Invalidate();
        base.OnMouseLeave(e);
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        SetScroll(_scroll - Math.Sign(e.Delta) * Dip(80));
        base.OnMouseWheel(e);
    }

    private void UpdateDrop(DragEventArgs e)
    {
        Point p = PointToClient(new Point(e.X, e.Y));
        SettingsDrag d = SettingsDrag.Get(e);
        bool files = e.Data != null && e.Data.GetDataPresent(DataFormats.FileDrop);
        if (d != null || files)
        {
            e.Effect = d != null ? DragDropEffects.Move : DragDropEffects.Copy;
            _dropHot = true;
            _insert = InsertionAt(p);
            if (_maxScroll > 0 && (p.X < Dip(30) || p.X > Width - Dip(30)))
                _scrollTimer.Start();
            else
                _scrollTimer.Stop();
        }
        else
        {
            e.Effect = DragDropEffects.None;
            _dropHot = false;
            _insert = -1;
        }
        Invalidate();
    }

    protected override void OnDragEnter(DragEventArgs e) { UpdateDrop(e); base.OnDragEnter(e); }
    protected override void OnDragOver(DragEventArgs e) { UpdateDrop(e); base.OnDragOver(e); }
    protected override void OnDragLeave(EventArgs e) { ClearDrop(); base.OnDragLeave(e); }

    protected override void OnDragDrop(DragEventArgs e)
    {
        int insertion = InsertionAt(PointToClient(new Point(e.X, e.Y)));
        SettingsDrag d = SettingsDrag.Get(e);
        ClearDrop();
        if (d != null)
        {
            if (AppDropped != null) AppDropped(d, insertion);
        }
        else if (e.Data != null && e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            string[] files = e.Data.GetData(DataFormats.FileDrop) as string[];
            if (files != null && FilesDropped != null) FilesDropped(files, insertion);
        }
        base.OnDragDrop(e);
    }

    private void ClearDrop()
    {
        _dropHot = false;
        _insert = -1;
        _scrollTimer.Stop();
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(SettingsUi.ParentColor(this));
        Color accent = SettingsUi.Accent;
        SettingsUi.Box(g, new Rectangle(0, 0, Width - 1, Height - 1),
            _dropHot ? SettingsUi.Mix(SettingsUi.Surface, accent, .08f) : SettingsUi.Surface,
            _dropHot ? accent : SettingsUi.Border, Dip(12));

        if (Count == 0)
        {
            SettingsUi.Label(g, "Drag apps here to add them to your dock", SettingsUi.Font(this, 11f, false),
                ClientRectangle, SettingsUi.Muted, true);
            return;
        }

        SettingsDrag drag = SettingsDrag.Current;
        int displaced = -1;
        if (_dropHot && drag != null && Count >= DockPinEditor.Capacity(_cfg))
        {
            int existing = DockPinEditor.IndexOf(_cfg.items, drag.Item.name);
            if (existing < 0 || existing >= DockPinEditor.Capacity(_cfg))
                displaced = Count - 1;
        }

        GraphicsState state = g.Save();
        g.SetClip(new Rectangle(Dip(4), Dip(2), Math.Max(1, Width - Dip(8)), Math.Max(1, Height - Dip(4))));
        for (int i = 0; i < _cells.Count && i < Count; i++)
        {
            Rectangle r = _cells[i];
            if (r.Right < 0 || r.Left > Width) continue;
            DockItem item = _cfg.items[i];
            bool hot = i == _hot;
            bool dragging = drag != null && string.Equals(drag.Item.name, item.name, StringComparison.OrdinalIgnoreCase);
            Color border = i == displaced ? Color.FromArgb(230, 180, 100) : (dragging ? accent : Color.Empty);
            SettingsUi.Box(g, new Rectangle(r.X, r.Y, r.Width - 1, r.Height - 1),
                hot ? SettingsUi.Hover : SettingsUi.Raised, border, Dip(9));

            int labelH = Dip(20);
            int icon = Math.Min(Dip(40), Math.Min(r.Width - Dip(16), r.Height - labelH - Dip(12)));
            icon = Math.Max(8, icon);
            int top = r.Y + Math.Max(Dip(4), (r.Height - icon - labelH - Dip(3)) / 2);
            SettingsUi.DrawIcon(g, item.name, DockConfigStore.Expand(item.icon), DockConfigStore.Expand(item.lnk),
                new Rectangle(r.X + (r.Width - icon) / 2, top, icon, icon));
            SettingsUi.Label(g, i == displaced ? "To overflow" : item.name,
                SettingsUi.Font(this, 8.5f, false),
                new Rectangle(r.X + Dip(3), top + icon + Dip(3), r.Width - Dip(6), labelH),
                i == displaced ? Color.FromArgb(230, 180, 100) : SettingsUi.Text, true);

            if (hot && drag == null)
            {
                Rectangle x = RemoveRect(r);
                using (var b = new SolidBrush(SettingsUi.Bg)) g.FillEllipse(b, x);
                x.Inflate(-Dip(3), -Dip(3));
                SettingsUi.Glyph(g, "close", x, SettingsUi.Text);
            }
        }

        if (_dropHot && _insert >= 0)
        {
            int idx = _insert;
            // A full dock places an appended new app before the displaced last app.
            if (displaced >= 0 && idx >= Count) idx = Count - 1;
            int x, y, h;
            if (idx < _cells.Count)
            {
                Rectangle r = _cells[idx];
                x = r.Left - Dip(4);
                y = r.Top;
                h = r.Height;
            }
            else
            {
                Rectangle r = _cells[_cells.Count - 1];
                x = r.Right + Dip(4);
                y = r.Top;
                h = r.Height;
            }
            using (var p = new Pen(accent, Math.Max(2, Dip(3))))
            {
                p.StartCap = LineCap.Round;
                p.EndCap = LineCap.Round;
                g.DrawLine(p, x, y + Dip(4), x, y + h - Dip(4));
            }
        }
        g.Restore(state);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _tip.Dispose();
            _scrollTimer.Dispose();
        }
        base.Dispose(disposing);
    }
}
