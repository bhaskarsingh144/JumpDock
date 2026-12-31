using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

internal static class SettingsUi
{
    public static readonly Color Bg = Color.FromArgb(30, 32, 36);
    public static readonly Color Surface = Color.FromArgb(36, 39, 44);
    public static readonly Color Raised = Color.FromArgb(48, 52, 59);
    public static readonly Color Hover = Color.FromArgb(60, 65, 74);
    public static readonly Color Border = Color.FromArgb(59, 64, 73);
    public static readonly Color Text = Color.FromArgb(230, 233, 239);
    public static readonly Color Muted = Color.FromArgb(158, 166, 179);
    public static readonly Color Danger = Color.FromArgb(235, 120, 120);
    public static Color Accent = DockAccent.Blue;

    private static readonly Dictionary<string, Font> Fonts = new Dictionary<string, Font>();

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);

    public static int Dpi(Control c)
    {
        try
        {
            Control p = c;
            while (p != null)
            {
                if (p.IsHandleCreated)
                {
                    uint d = GetDpiForWindow(p.Handle);
                    if (d >= 96) return (int)d;
                    break;
                }
                p = p.Parent;
            }
        }
        catch { }
        try
        {
            using (Graphics g = Graphics.FromHwnd(IntPtr.Zero))
                return Math.Max(96, (int)Math.Round(g.DpiX));
        }
        catch { return 96; }
    }

    [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
    private static extern int SetWindowTheme(IntPtr hwnd, string subApp, string subId);

    public static void DarkScroll(Control c)
    {
        Action apply = delegate
        {
            try { SetWindowTheme(c.Handle, "DarkMode_Explorer", null); }
            catch { }
        };
        c.HandleCreated += delegate { apply(); };
        if (c.IsHandleCreated) apply();
    }

    public static int Px(Control c, int dip)
    {
        return DisplayScale.DipPx(c, dip);
    }

    public static Font Font(Control c, float pt, bool bold)
    {
        int dpi = Dpi(c);
        float fit = DisplayScale.Active.Fit > 0.5f ? DisplayScale.Active.Fit : 1f;
        float text = DisplayScale.Active.TextFit > 0.5f ? DisplayScale.Active.TextFit : 1f;
        string key = dpi.ToString() + "|" + fit.ToString("0.00") + "|" + text.ToString("0.00") + "|"
            + pt.ToString(System.Globalization.CultureInfo.InvariantCulture) + "|" + bold;
        Font f;
        if (!Fonts.TryGetValue(key, out f))
        {
            f = new Font(bold ? "Segoe UI Semibold" : "Segoe UI", pt * dpi / 72f * fit * text, FontStyle.Regular, GraphicsUnit.Pixel);
            Fonts[key] = f;
        }
        return f;
    }

    public static Color Mix(Color a, Color b, float t)
    {
        return Color.FromArgb(255,
            (int)(a.R + (b.R - a.R) * t),
            (int)(a.G + (b.G - a.G) * t),
            (int)(a.B + (b.B - a.B) * t));
    }

    public static void Box(Graphics g, Rectangle r, Color fill, Color border, int radius)
    {
        if (r.Width < 2 || r.Height < 2) return;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (GraphicsPath path = DockForm.RoundPath(r, radius))
        {
            if (!fill.IsEmpty)
                using (var b = new SolidBrush(fill)) g.FillPath(b, path);
            if (!border.IsEmpty)
                using (var p = new Pen(border, 1f)) g.DrawPath(p, path);
        }
    }

    public static void Label(Graphics g, string text, Font font, Rectangle r, Color color, bool center)
    {
        TextFormatFlags flags = TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis |
            TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding;
        flags |= center ? TextFormatFlags.HorizontalCenter : TextFormatFlags.Left;
        TextRenderer.DrawText(g, text ?? "", font, r, color, flags);
    }

    public static Color ParentColor(Control c)
    {
        Control p = c.Parent;
        while (p != null)
        {
            if (p.BackColor.A == 255) return p.BackColor;
            p = p.Parent;
        }
        return Bg;
    }

    public static void DrawIcon(Graphics g, string name, string icon, string lnk, Rectangle r)
    {
        if (!string.IsNullOrEmpty(lnk) && lnk.IndexOf('\n') >= 0)
            lnk = lnk.Split('\n')[0];
        try
        {
            Bitmap bmp = IconCache.Get(name, icon, lnk, Math.Max(8, r.Width));
            if (bmp != null)
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.DrawImage(bmp, r);
            }
        }
        catch { }
    }

    public static void Cross(Graphics g, Rectangle r, Color color, float width)
    {
        using (var p = new Pen(color, width))
        {
            p.StartCap = LineCap.Round;
            p.EndCap = LineCap.Round;
            g.DrawLine(p, r.Left, r.Top, r.Right, r.Bottom);
            g.DrawLine(p, r.Right, r.Top, r.Left, r.Bottom);
        }
    }

    public static void Glyph(Graphics g, string glyph, Rectangle r, Color color)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        float x = r.X, y = r.Y, w = r.Width, h = r.Height;
        using (var p = new Pen(color, Math.Max(1.4f, w / 12f)))
        {
            p.StartCap = LineCap.Round;
            p.EndCap = LineCap.Round;
            p.LineJoin = LineJoin.Round;
            switch (glyph)
            {
                case "close":
                    Cross(g, new Rectangle((int)(x + w * .2f), (int)(y + h * .2f), (int)(w * .6f), (int)(h * .6f)), color, p.Width);
                    break;
                case "plus":
                    g.DrawLine(p, x + w * .2f, y + h * .5f, x + w * .8f, y + h * .5f);
                    g.DrawLine(p, x + w * .5f, y + h * .2f, x + w * .5f, y + h * .8f);
                    break;
                case "minus":
                    g.DrawLine(p, x + w * .2f, y + h * .5f, x + w * .8f, y + h * .5f);
                    break;
                case "apps":
                    float s = w * .34f;
                    g.DrawRectangle(p, x + w * .08f, y + h * .08f, s, s);
                    g.DrawRectangle(p, x + w * .58f, y + h * .08f, s, s);
                    g.DrawRectangle(p, x + w * .08f, y + h * .58f, s, s);
                    g.DrawRectangle(p, x + w * .58f, y + h * .58f, s, s);
                    break;
                case "appearance":
                    g.DrawEllipse(p, x + w * .08f, y + h * .08f, w * .84f, h * .84f);
                    using (var b = new SolidBrush(color))
                        g.FillPie(b, x + w * .08f, y + h * .08f, w * .84f, h * .84f, 90, 180);
                    break;
                case "dock":
                    g.DrawRectangle(p, x + w * .05f, y + h * .12f, w * .9f, h * .76f);
                    g.DrawLine(p, x + w * .05f, y + h * .38f, x + w * .95f, y + h * .38f);
                    break;
                case "chrome":
                    g.DrawEllipse(p, x + w * .08f, y + h * .08f, w * .84f, h * .84f);
                    g.DrawEllipse(p, x + w * .32f, y + h * .08f, w * .36f, h * .84f);
                    g.DrawLine(p, x + w * .08f, y + h * .5f, x + w * .92f, y + h * .5f);
                    break;
                case "search":
                    g.DrawEllipse(p, x + w * .1f, y + h * .1f, w * .55f, h * .55f);
                    g.DrawLine(p, x + w * .58f, y + h * .58f, x + w * .9f, y + h * .9f);
                    break;
                case "left":
                    g.DrawLines(p, new PointF[] { new PointF(x + w * .62f, y + h * .2f), new PointF(x + w * .32f, y + h * .5f), new PointF(x + w * .62f, y + h * .8f) });
                    break;
                case "right":
                    g.DrawLines(p, new PointF[] { new PointF(x + w * .38f, y + h * .2f), new PointF(x + w * .68f, y + h * .5f), new PointF(x + w * .38f, y + h * .8f) });
                    break;
            }
        }
    }

    public static ContextMenuStrip Menu()
    {
        var m = new ContextMenuStrip();
        m.Renderer = new ToolStripProfessionalRenderer(new DarkMenuColors());
        m.BackColor = Surface;
        m.ForeColor = Text;
        m.ShowImageMargin = false;
        m.Padding = new Padding(4);
        return m;
    }

    public static ToolStripMenuItem MenuItem(ContextMenuStrip m, string text, Action action)
    {
        var item = new ToolStripMenuItem(text);
        item.ForeColor = Text;
        item.BackColor = Surface;
        item.Padding = new Padding(8, 5, 8, 5);
        item.Click += delegate { action(); };
        m.Items.Add(item);
        return item;
    }

    private sealed class DarkMenuColors : ProfessionalColorTable
    {
        public override Color ToolStripDropDownBackground { get { return Surface; } }
        public override Color MenuBorder { get { return Border; } }
        public override Color MenuItemBorder { get { return Hover; } }
        public override Color MenuItemSelected { get { return Hover; } }
        public override Color SeparatorDark { get { return Border; } }
        public override Color SeparatorLight { get { return Border; } }
        public override Color ImageMarginGradientBegin { get { return Surface; } }
        public override Color ImageMarginGradientMiddle { get { return Surface; } }
        public override Color ImageMarginGradientEnd { get { return Surface; } }
    }
}

internal class SettingsPanel : Panel
{
    public SettingsPanel()
    {
        DoubleBuffered = true;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
    }
}

internal sealed class SettingsButton : Button
{
    private bool _hot;
    private bool _down;
    public bool Primary;
    public bool Selected;
    public bool Quiet;
    public bool LeftAlign;
    public string Glyph;

    public SettingsButton(string text)
    {
        Text = text;
        AccessibleName = text;
        FlatStyle = FlatStyle.Flat;
        FlatAppearance.BorderSize = 0;
        Cursor = Cursors.Hand;
        UseVisualStyleBackColor = false;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
    }

    protected override void OnMouseEnter(EventArgs e) { _hot = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _hot = false; _down = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseDown(MouseEventArgs e) { if (e.Button == MouseButtons.Left) { _down = true; Invalidate(); } base.OnMouseDown(e); }
    protected override void OnMouseUp(MouseEventArgs e) { _down = false; Invalidate(); base.OnMouseUp(e); }
    protected override void OnTextChanged(EventArgs e) { AccessibleName = Text; Invalidate(); base.OnTextChanged(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.Clear(SettingsUi.ParentColor(this));
        Color fill = SettingsUi.Raised;
        Color ink = SettingsUi.Text;
        if (Quiet) fill = SettingsUi.ParentColor(this);
        if (Selected)
        {
            fill = SettingsUi.Mix(SettingsUi.Raised, SettingsUi.Accent, .22f);
            ink = SettingsUi.Text;
        }
        if (Primary)
        {
            fill = SettingsUi.Accent;
            ink = Color.FromArgb(20, 23, 28);
        }
        if (Enabled && (_hot || _down))
        {
            if (Primary) fill = SettingsUi.Mix(fill, Color.White, .15f);
            else fill = _down ? SettingsUi.Mix(SettingsUi.Hover, SettingsUi.Accent, .15f) :
                (Selected ? SettingsUi.Mix(fill, Color.White, .06f) : SettingsUi.Hover);
        }
        if (!Enabled)
        {
            ink = SettingsUi.Mix(SettingsUi.Muted, SettingsUi.Bg, .45f);
            if (!Quiet) fill = SettingsUi.Surface;
        }
        Rectangle r = new Rectangle(0, 0, Width - 1, Height - 1);
        Color border = Focused && ShowFocusCues ? SettingsUi.Accent : Color.Empty;
        SettingsUi.Box(g, r, fill, border, SettingsUi.Px(this, 8));

        int gs = SettingsUi.Px(this, 18);
        if (!string.IsNullOrEmpty(Glyph))
        {
            int gx = LeftAlign ? SettingsUi.Px(this, 12) : (Width - gs) / 2;
            SettingsUi.Glyph(g, Glyph, new Rectangle(gx, (Height - gs) / 2, gs, gs), Selected ? SettingsUi.Accent : ink);
        }
        if (LeftAlign)
        {
            int left = SettingsUi.Px(this, string.IsNullOrEmpty(Glyph) ? 12 : 42);
            SettingsUi.Label(g, Text, SettingsUi.Font(this, 10.5f, Selected),
                new Rectangle(left, 0, Math.Max(1, Width - left - SettingsUi.Px(this, 8)), Height), ink, false);
        }
        else if (string.IsNullOrEmpty(Glyph))
        {
            SettingsUi.Label(g, Text, SettingsUi.Font(this, 10f, Primary || Selected),
                new Rectangle(SettingsUi.Px(this, 6), 0, Math.Max(1, Width - SettingsUi.Px(this, 12)), Height), ink, true);
        }
    }
}

/// <summary>Segmented single-choice control with keyboard support.</summary>
internal sealed class SettingsChoice : Control
{
    private readonly string[] _values;
    private readonly string[] _labels;
    private int _index;
    private int _hot = -1;
    public bool Swatches;
    public event EventHandler Changed;

    public SettingsChoice(string[] values, string[] labels)
    {
        _values = values;
        _labels = labels ?? values;
        Cursor = Cursors.Hand;
        TabStop = true;
        AccessibleRole = AccessibleRole.ComboBox;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
    }

    public string Value
    {
        get { return _values[_index]; }
        set
        {
            for (int i = 0; i < _values.Length; i++)
                if (string.Equals(_values[i], value, StringComparison.OrdinalIgnoreCase))
                {
                    _index = i;
                    Invalidate();
                    return;
                }
        }
    }

    private Rectangle Segment(int i)
    {
        int pad = SettingsUi.Px(this, 3);
        int w = Width - pad * 2;
        int a = pad + w * i / _values.Length;
        int b = pad + w * (i + 1) / _values.Length;
        return new Rectangle(a, pad, Math.Max(1, b - a), Math.Max(1, Height - pad * 2));
    }

    private int Hit(Point p)
    {
        for (int i = 0; i < _values.Length; i++)
            if (Segment(i).Contains(p)) return i;
        return -1;
    }

    private void Choose(int i)
    {
        if (i < 0 || i >= _values.Length || i == _index) return;
        _index = i;
        Invalidate();
        if (Changed != null) Changed(this, EventArgs.Empty);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        int h = Hit(e.Location);
        if (h != _hot) { _hot = h; Invalidate(); }
        base.OnMouseMove(e);
    }

    protected override void OnMouseLeave(EventArgs e) { _hot = -1; Invalidate(); base.OnMouseLeave(e); }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left) { Focus(); Choose(Hit(e.Location)); }
        base.OnMouseDown(e);
    }

    protected override bool IsInputKey(Keys keyData)
    {
        return keyData == Keys.Left || keyData == Keys.Right || base.IsInputKey(keyData);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Left) { Choose(_index - 1); e.Handled = true; }
        if (e.KeyCode == Keys.Right) { Choose(_index + 1); e.Handled = true; }
        base.OnKeyDown(e);
    }

    protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
    protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.Clear(SettingsUi.ParentColor(this));
        SettingsUi.Box(g, new Rectangle(0, 0, Width - 1, Height - 1), SettingsUi.Bg,
            Focused && ShowFocusCues ? SettingsUi.Accent : SettingsUi.Border, SettingsUi.Px(this, 9));
        for (int i = 0; i < _values.Length; i++)
        {
            Rectangle r = Segment(i);
            if (i == _index)
                SettingsUi.Box(g, r, SettingsUi.Mix(SettingsUi.Raised, SettingsUi.Accent, .25f), Color.Empty, SettingsUi.Px(this, 6));
            else if (i == _hot)
                SettingsUi.Box(g, r, SettingsUi.Hover, Color.Empty, SettingsUi.Px(this, 6));
            Font f = SettingsUi.Font(this, 9.5f, i == _index);
            Color ink = i == _index ? SettingsUi.Text : SettingsUi.Muted;
            if (Swatches)
            {
                int d = SettingsUi.Px(this, 10);
                int tw = TextRenderer.MeasureText(_labels[i], f).Width;
                int x = r.X + (r.Width - tw - d - SettingsUi.Px(this, 4)) / 2;
                using (var b = new SolidBrush(DockAccent.FromKey(_values[i])))
                    g.FillEllipse(b, x, r.Y + (r.Height - d) / 2, d, d);
                SettingsUi.Label(g, _labels[i], f,
                    new Rectangle(x + d + SettingsUi.Px(this, 5), r.Y, tw + SettingsUi.Px(this, 4), r.Height), ink, false);
            }
            else
                SettingsUi.Label(g, _labels[i], f, r, ink, true);
        }
    }
}

internal sealed class SettingsStepper : Control
{
    private readonly SettingsButton _minus;
    private readonly SettingsButton _plus;
    private int _value;
    private readonly int _min;
    private readonly int _max;
    public string Suffix = "";
    public event EventHandler Changed;

    public SettingsStepper(int min, int max, int value)
    {
        _min = min;
        _max = max;
        _value = Math.Max(min, Math.Min(max, value));
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        _minus = new SettingsButton("") { Glyph = "minus", AccessibleName = "Decrease" };
        _plus = new SettingsButton("") { Glyph = "plus", AccessibleName = "Increase" };
        _minus.Click += delegate { Set(_value - 1); };
        _plus.Click += delegate { Set(_value + 1); };
        Controls.Add(_minus);
        Controls.Add(_plus);
        BackColor = SettingsUi.Bg;
        UpdateButtons();
    }

    public int Value { get { return _value; } }

    private void Set(int value)
    {
        value = Math.Max(_min, Math.Min(_max, value));
        if (value == _value) return;
        _value = value;
        UpdateButtons();
        Invalidate();
        if (Changed != null) Changed(this, EventArgs.Empty);
    }

    private void UpdateButtons()
    {
        _minus.Enabled = _value > _min;
        _plus.Enabled = _value < _max;
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        if (_minus == null) return;
        int p = SettingsUi.Px(this, 3);
        int s = Math.Max(1, Height - p * 2);
        _minus.SetBounds(p, p, s, s);
        _plus.SetBounds(Width - p - s, p, s, s);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.Clear(SettingsUi.ParentColor(this));
        SettingsUi.Box(e.Graphics, new Rectangle(0, 0, Width - 1, Height - 1), SettingsUi.Bg, SettingsUi.Border, SettingsUi.Px(this, 9));
        SettingsUi.Label(e.Graphics, _value.ToString() + Suffix, SettingsUi.Font(this, 10.5f, true),
            ClientRectangle, SettingsUi.Text, true);
    }
}

internal sealed class SettingsToggle : CheckBox
{
    private bool _hot;

    public SettingsToggle()
    {
        Cursor = Cursors.Hand;
        AutoSize = false;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
    }

    protected override void OnMouseEnter(EventArgs e) { _hot = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _hot = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnCheckedChanged(EventArgs e) { Invalidate(); base.OnCheckedChanged(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.Clear(SettingsUi.ParentColor(this));
        int w = SettingsUi.Px(this, 46), h = SettingsUi.Px(this, 26);
        Rectangle r = new Rectangle(Width - w - 1, (Height - h) / 2, w, h);
        Color fill = Checked ? SettingsUi.Accent : (_hot ? SettingsUi.Hover : SettingsUi.Raised);
        SettingsUi.Box(g, r, fill, Focused && ShowFocusCues ? SettingsUi.Accent : SettingsUi.Border, h / 2);
        int p = SettingsUi.Px(this, 4);
        int d = h - p * 2;
        using (var b = new SolidBrush(Checked ? Color.FromArgb(24, 26, 30) : SettingsUi.Text))
            g.FillEllipse(b, Checked ? r.Right - p - d : r.X + p, r.Y + p, d, d);
        SettingsUi.Label(g, Checked ? "On" : "Off", SettingsUi.Font(this, 10f, false),
            new Rectangle(0, 0, Math.Max(1, r.X - SettingsUi.Px(this, 10)), Height), SettingsUi.Muted, false);
    }
}

internal sealed class SettingsInput : SettingsPanel
{
    public readonly TextBox Box;
    private readonly string _placeholder;
    private readonly bool _search;

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SendMessage(IntPtr hwnd, int msg, IntPtr wParam, string lParam);

    public SettingsInput(string placeholder, bool search)
    {
        _placeholder = placeholder;
        _search = search;
        BackColor = SettingsUi.Surface;
        Box = new TextBox
        {
            BorderStyle = BorderStyle.None,
            BackColor = SettingsUi.Surface,
            ForeColor = SettingsUi.Text,
            AccessibleName = placeholder
        };
        Controls.Add(Box);
        Box.HandleCreated += delegate { SendMessage(Box.Handle, 0x1501, new IntPtr(1), _placeholder); };
        Box.GotFocus += delegate { Invalidate(); };
        Box.LostFocus += delegate { Invalidate(); };
        MouseDown += delegate { Box.Focus(); };
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        Arrange();
    }

    public void Arrange()
    {
        if (Box == null) return;
        Box.Font = SettingsUi.Font(this, 10.5f, false);
        int left = SettingsUi.Px(this, _search ? 38 : 12);
        int h = Box.PreferredHeight;
        Box.SetBounds(left, Math.Max(0, (Height - h) / 2), Math.Max(10, Width - left - SettingsUi.Px(this, 12)), h);
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.Clear(SettingsUi.ParentColor(this));
        SettingsUi.Box(g, new Rectangle(0, 0, Width - 1, Height - 1), SettingsUi.Surface,
            Box.Focused ? SettingsUi.Accent : SettingsUi.Border, SettingsUi.Px(this, 9));
        if (_search)
        {
            int s = SettingsUi.Px(this, 16);
            SettingsUi.Glyph(g, "search", new Rectangle(SettingsUi.Px(this, 12), (Height - s) / 2, s, s), SettingsUi.Muted);
        }
    }
}

internal sealed class SettingsDrag
{
    public const string Format = "JumpDock.SettingsAppDrag";
    public static SettingsDrag Current;
    public DockItem Item;
    public CatalogApp App;
    public bool FromDock;

    public static void Start(Control source, SettingsDrag drag)
    {
        Current = drag;
        try
        {
            var data = new DataObject();
            data.SetData(Format, "app");
            source.DoDragDrop(data, DragDropEffects.Move);
        }
        finally
        {
            Current = null;
        }
    }

    public static SettingsDrag Get(DragEventArgs e)
    {
        if (Current != null && e.Data != null && e.Data.GetDataPresent(Format))
            return Current;
        return null;
    }

    public static bool Threshold(Point a, Point b)
    {
        Size s = SystemInformation.DragSize;
        return Math.Abs(a.X - b.X) >= Math.Max(4, s.Width / 2) ||
               Math.Abs(a.Y - b.Y) >= Math.Max(4, s.Height / 2);
    }
}
