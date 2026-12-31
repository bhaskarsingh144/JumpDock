using System;
using System.Drawing;
using System.Management;
using System.Runtime.InteropServices;
using System.Windows.Forms;

// Layout scale for the screen under the dock. Remeasured on start, DPI change, display change.
//
// Model (PerMonitorV2), same idea as QuickView:
//   Layout DIPs:  px = dip * (Dpi/96) * Fit
// Fit follows logical height (physical * 96 / Dpi). Soft laptop/panel floors
// avoid fighting Windows scale on 15–17" FHD / 2.8K panels.
// Desktop FHD panels ≥22" (typical 24" 1080p offices) shrink more than the
// laptop 0.88 curve so 96 DIP dock icons stay Windows-like in physical size.

internal struct DisplayProfile
{
    public int PhysW;
    public int PhysH;
    public float Dpi;
    public float LogicW;
    public float LogicH;
    public float DiagonalIn;
    public float Fit;
    public float TextFit;
    public bool SixteenTen;
    public bool Ultrawide;
    public bool HasHardwareDiagonal;
}

internal static class DisplayScale
{
    public static DisplayProfile Active;

    public static DisplayProfile Measure(float dpi)
    {
        return Measure(dpi, Screen.PrimaryScreen.Bounds, Screen.PrimaryScreen.DeviceName);
    }

    public static DisplayProfile Measure(float dpi, Rectangle bounds)
    {
        string device = null;
        try
        {
            Screen[] screens = Screen.AllScreens;
            for (int i = 0; i < screens.Length; i++)
            {
                if (screens[i].Bounds == bounds || screens[i].Bounds.IntersectsWith(bounds))
                {
                    device = screens[i].DeviceName;
                    break;
                }
            }
        }
        catch { }
        return Measure(dpi, bounds, device);
    }

    public static DisplayProfile Measure(float dpi, Rectangle bounds, string deviceName)
    {
        if (dpi < 96f)
            dpi = 96f;
        if (bounds.Width < 1 || bounds.Height < 1)
            bounds = Screen.PrimaryScreen.Bounds;
        DisplayProfile p = new DisplayProfile();
        p.PhysW = bounds.Width;
        p.PhysH = bounds.Height;
        p.Dpi = dpi;
        p.LogicW = bounds.Width * 96f / dpi;
        p.LogicH = bounds.Height * 96f / dpi;
        float ratio = AspectRatio(p.LogicW, p.LogicH);
        p.SixteenTen = IsSixteenTen(ratio);
        p.Ultrawide = IsUltrawide(ratio);
        bool hardware;
        p.DiagonalIn = ResolveDiagonalInches(bounds, dpi, p.SixteenTen, deviceName, out hardware);
        p.HasHardwareDiagonal = hardware;
        p.Fit = ComputeFit(p);
        p.TextFit = ComputeTextFit(p);
        Active = p;
        return p;
    }

    public static Rectangle BoundsForCursor()
    {
        try { return Screen.FromPoint(Control.MousePosition).Bounds; }
        catch { return Screen.PrimaryScreen.Bounds; }
    }

    /// <summary>Build a profile for tests without touching Screen.</summary>
    public static DisplayProfile FromPhysical(int physW, int physH, float dpi, float diagonalIn, bool sixteenTen)
    {
        if (dpi < 96f)
            dpi = 96f;
        DisplayProfile p = new DisplayProfile();
        p.PhysW = physW;
        p.PhysH = physH;
        p.Dpi = dpi;
        p.LogicW = physW * 96f / dpi;
        p.LogicH = physH * 96f / dpi;
        p.DiagonalIn = diagonalIn;
        p.HasHardwareDiagonal = diagonalIn > 0f;
        p.SixteenTen = sixteenTen;
        p.Ultrawide = IsUltrawide(AspectRatio(p.LogicW, p.LogicH));
        p.Fit = ComputeFit(p);
        p.TextFit = ComputeTextFit(p);
        return p;
    }

    public static int Px(int dip, float dpi, float fit)
    {
        if (dip <= 0)
            return 0;
        if (dpi < 96f)
            dpi = 96f;
        if (fit < 0.62f)
            fit = 0.62f;
        if (fit > 1f)
            fit = 1f;
        int px = (int)Math.Round(dip * (dpi / 96f) * fit);
        return px < 1 ? 1 : px;
    }

    /// <summary>
    /// WinForms DeviceDpi stays 96 on this PerMonitorV2 process even when the
    /// monitor is 150–200%. Menus must follow GetDpiForWindow, same as pre-polish.
    /// </summary>
    public static float DpiFor(Control c)
    {
        try
        {
            Control p = c;
            while (p != null)
            {
                if (p.IsHandleCreated)
                {
                    uint d = GetDpiForWindow(p.Handle);
                    if (d >= 96)
                        return d;
                    break;
                }
                p = p.Parent;
            }
        }
        catch { }
        try
        {
            using (Graphics g = Graphics.FromHwnd(IntPtr.Zero))
                return Math.Max(96f, g.DpiX);
        }
        catch { }
        if (Active.Dpi >= 96f)
            return Active.Dpi;
        return 96f;
    }

    public static int DipPx(Control c, int dip)
    {
        return Px(dip, DpiFor(c), ChromeFit);
    }

    /// <summary>
    /// Settings, All apps, and jump menus used DPI-only sizing before the 24" dock shrink.
    /// Keep that on laptop panels. Follow dock Fit only on desktop FHD so those menus
    /// do not stay oversized next to a smaller 24" dock.
    /// </summary>
    public static float ChromeFit
    {
        get
        {
            if (Active.Fit < 0.5f)
                return 1f;
            if (IsDesktopFhd(Active))
                return Active.Fit;
            return 1f;
        }
    }

    public static float ComputeFit(DisplayProfile p)
    {
        float fit = FitFromLogicalHeight(p.LogicH);
        float scale = p.Dpi / 96f;

        float floor = LaptopFloor(p.DiagonalIn, p.SixteenTen);
        float panel = StandardPanelFloor(p.PhysW, p.PhysH, p.DiagonalIn, p.SixteenTen);
        float want = Math.Max(floor, panel);

        if (want > 0f && fit < want)
        {
            if (scale >= 1.2f)
                fit = Math.Min(want, fit + 0.04f);
            else
                fit = want;
        }

        if (p.Ultrawide && fit > 0.94f && p.LogicH < 1200f)
            fit = 0.94f;

        // 24" 1080p @100%: Phys/Dpi looks ~23" even on laptops, so only shrink
        // when EDID/GDI reports a desktop-class diagonal.
        if (IsDesktopFhd(p) && fit > 0.66f)
            fit = 0.66f;

        if (fit > 1f)
            fit = 1f;
        if (fit < 0.62f)
            fit = 0.62f;
        return fit;
    }

    /// <summary>Desktop FHD ≥22" — dock should shrink more than the laptop 0.88 curve.</summary>
    public static bool IsDesktopFhd(DisplayProfile p)
    {
        if (!Near(p.PhysW, 1920) || !Near(p.PhysH, 1080))
            return false;
        return p.HasHardwareDiagonal && p.DiagonalIn >= 22f;
    }

    /// <summary>Optional Point-font tighten on compact laptop panels (menus already Dip).</summary>
    public static float ComputeTextFit(DisplayProfile p)
    {
        bool compactLaptop = p.DiagonalIn > 0f && p.DiagonalIn <= 17.5f
            && p.PhysH > 0 && p.PhysH <= 1200;
        if (!compactLaptop && p.DiagonalIn <= 0f && p.PhysH >= 1000 && p.PhysH <= 1200
            && (Near(p.PhysW, 1920) || (p.SixteenTen && p.PhysH >= 1100)))
            compactLaptop = true;

        if (!compactLaptop)
            return 1f;

        float scale = p.Dpi / 96f;
        if (scale >= 1.45f)
            return 0.88f;
        if (scale >= 1.2f)
            return 0.90f;
        return 0.92f;
    }

    public static float FitFromLogicalHeight(float h)
    {
        if (h >= 1600f)
            return 1f;
        if (h >= 1440f)
            return 1f;
        if (h >= 1280f)
            return 0.97f;
        if (h >= 1200f)
            return 0.94f;
        if (h >= 1080f)
            return 0.88f;
        if (h >= 1024f)
            return 0.82f;
        if (h >= 900f)
            return 0.74f;
        if (h >= 800f)
            return 0.70f;
        if (h >= 768f)
            return 0.66f;
        return 0.62f;
    }

    private static float LaptopFloor(float diagonalIn, bool sixteenTen)
    {
        if (diagonalIn <= 0f || diagonalIn > 18.5f)
            return 0f;
        if (diagonalIn >= 15.0f)
            return sixteenTen ? 0.80f : 0.76f;
        if (diagonalIn >= 13.0f)
            return sixteenTen ? 0.76f : 0.72f;
        return sixteenTen ? 0.72f : 0.68f;
    }

    private static float StandardPanelFloor(int physW, int physH, float diagonalIn, bool sixteenTen)
    {
        int w = physW;
        int h = physH;
        if (Near(w, 1920) && Near(h, 1200))
        {
            if (diagonalIn > 0f && diagonalIn < 15.0f)
                return 0.76f;
            return Laptopish(diagonalIn) ? 0.80f : 0f;
        }
        if (Near(w, 1920) && Near(h, 1080))
        {
            if (diagonalIn > 0f && diagonalIn < 15.0f)
                return 0.72f;
            return Laptopish(diagonalIn) ? 0.76f : 0f;
        }
        if (Near(w, 2240) && Near(h, 1400))
            return 0.80f;
        if (Near(w, 2560) && Near(h, 1600))
            return Laptopish(diagonalIn) ? 0.88f : 0f;
        if (Near(w, 2560) && Near(h, 1440))
            return Laptopish(diagonalIn) ? 0.86f : 0f;
        if (Near(w, 2880) && Near(h, 1800))
            return Laptopish(diagonalIn) ? 0.88f : 0f;
        if (Near(w, 3072) && Near(h, 1920))
            return Laptopish(diagonalIn) ? 0.88f : 0f;
        if (Near(w, 3840) && Near(h, 2400))
            return Laptopish(diagonalIn) ? 0.90f : 0f;
        if (Near(w, 3840) && Near(h, 2160))
            return 0f;
        if (Near(w, 3440) && Near(h, 1440))
            return 0f;
        if (Near(w, 1366) && Near(h, 768))
            return 0.62f;
        if (Near(w, 1600) && Near(h, 900))
            return Laptopish(diagonalIn) ? 0.68f : 0f;
        if (sixteenTen && Laptopish(diagonalIn) && h >= 1100 && h <= 1300)
        {
            if (diagonalIn > 0f && diagonalIn < 15.0f)
                return 0.76f;
            return 0.80f;
        }
        return 0f;
    }

    private static bool Laptopish(float diagonalIn)
    {
        if (diagonalIn <= 0f)
            return true;
        return diagonalIn <= 18.5f;
    }

    private static bool Near(int value, int target)
    {
        int d = value - target;
        if (d < 0)
            d = -d;
        return d <= 16;
    }

    private static float AspectRatio(float w, float h)
    {
        if (h < 1f)
            return 0f;
        return w / h;
    }

    private static bool IsSixteenTen(float ratio)
    {
        return ratio >= 1.53f && ratio <= 1.67f;
    }

    private static bool IsUltrawide(float ratio)
    {
        return ratio >= 2.0f && ratio <= 3.6f;
    }

    private static float ResolveDiagonalInches(Rectangle bounds, float dpi, bool sixteenTen, string deviceName, out bool hardware)
    {
        hardware = false;
        float estimated = EstimatedDiagonalInches(bounds, dpi);
        float edid = TryEdidDiagonalInches(bounds, sixteenTen, estimated);
        if (edid >= 10f && edid <= 45f)
        {
            hardware = true;
            return edid;
        }
        float gdi = TryGdiDiagonalInches(deviceName);
        if (gdi >= 10f && gdi <= 45f)
        {
            hardware = true;
            return gdi;
        }
        // Phys/Dpi is not true inches once Windows scale is not 100%.
        if (dpi > 96.5f)
            return 0f;
        if (estimated >= 10f && estimated <= 45f)
            return estimated;
        return 0f;
    }

    private static float EstimatedDiagonalInches(Rectangle bounds, float dpi)
    {
        float w = bounds.Width / dpi;
        float h = bounds.Height / dpi;
        return (float)Math.Sqrt(w * w + h * h);
    }

    private static float TryEdidDiagonalInches(Rectangle bounds, bool sixteenTen, float estimated)
    {
        try
        {
            float screenAspect = bounds.Height < 1 ? 0f : (float)bounds.Width / bounds.Height;
            float best = 0f;
            float bestScore = float.MaxValue;
            using (ManagementObjectSearcher searcher = new ManagementObjectSearcher(
                "root\\wmi", "SELECT MaxHorizontalImageSize, MaxVerticalImageSize FROM WmiMonitorBasicDisplayParams"))
            using (ManagementObjectCollection list = searcher.Get())
            {
                foreach (ManagementObject row in list)
                {
                    using (row)
                    {
                        object ow = row["MaxHorizontalImageSize"];
                        object oh = row["MaxVerticalImageSize"];
                        if (ow == null || oh == null)
                            continue;
                        float cmW = Convert.ToSingle(ow);
                        float cmH = Convert.ToSingle(oh);
                        if (cmW < 5f || cmH < 5f)
                            continue;
                        float diagIn = (float)Math.Sqrt(cmW * cmW + cmH * cmH) / 2.54f;
                        float aspect = cmW / cmH;
                        bool edidTen = IsSixteenTen(aspect);
                        float aspectDelta = Math.Abs(aspect - screenAspect);
                        float sizeDelta = Math.Abs(diagIn - estimated);
                        float score = aspectDelta * 40f + sizeDelta;
                        if (sixteenTen == edidTen)
                            score -= 2f;
                        if (score < bestScore)
                        {
                            bestScore = score;
                            best = diagIn;
                        }
                    }
                }
            }
            return best;
        }
        catch
        {
            return 0f;
        }
    }

    private static float TryGdiDiagonalInches(string deviceName)
    {
        IntPtr hdc = IntPtr.Zero;
        bool own = false;
        try
        {
            if (!string.IsNullOrEmpty(deviceName))
            {
                hdc = CreateDC(deviceName, deviceName, null, IntPtr.Zero);
                own = hdc != IntPtr.Zero;
            }
            if (hdc == IntPtr.Zero)
            {
                hdc = GetDC(IntPtr.Zero);
                own = false;
            }
            if (hdc == IntPtr.Zero)
                return 0f;
            int mmW = GetDeviceCaps(hdc, 4);
            int mmH = GetDeviceCaps(hdc, 6);
            if (mmW < 50 || mmH < 50)
                return 0f;
            float diagIn = (float)Math.Sqrt((double)mmW * mmW + (double)mmH * mmH) / 25.4f;
            return diagIn;
        }
        catch
        {
            return 0f;
        }
        finally
        {
            if (hdc != IntPtr.Zero)
            {
                if (own)
                    DeleteDC(hdc);
                else
                    ReleaseDC(IntPtr.Zero, hdc);
            }
        }
    }

    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateDC(string lpszDriver, string lpszDevice, string lpszOutput, IntPtr lpInitData);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteDC(IntPtr hdc);

    [DllImport("gdi32.dll")]
    private static extern int GetDeviceCaps(IntPtr hdc, int nIndex);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern IntPtr GetDC(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);
}
