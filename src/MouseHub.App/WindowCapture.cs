using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace MouseHub;

sealed class WinInfo
{
    public long Handle;
    public string Title = "", Proc = "";
    public bool Minimized;
    public override string ToString() { return (Proc.Length > 0 ? Proc + "  ·  " : "") + Title + (Minimized ? "  (minimizada)" : ""); }
}

/// <summary>Lista e captura janelas do Windows (PrintWindow com conteúdo completo: funciona mesmo com a janela coberta por outras).</summary>
static class WindowCapture
{
    struct RECT { public int L, T, R, B; }
    delegate bool EnumProc(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc p, IntPtr l);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr h, StringBuilder sb, int max);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder sb, int max);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll")] public static extern bool IsWindow(IntPtr h);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr h, uint cmd);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] static extern int GetWindowLong(IntPtr h, int index);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] static extern bool PrintWindow(IntPtr h, IntPtr hdc, uint flags);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr h, int attr, out int val, int size);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr h, int attr, out RECT val, int size);

    const int GWL_EXSTYLE = -20, WS_EX_TOOLWINDOW = 0x80, WS_EX_APPWINDOW = 0x40000;
    const int DWMWA_CLOAKED = 14, DWMWA_EXTENDED_FRAME_BOUNDS = 9;
    const uint GW_OWNER = 4, PW_RENDERFULLCONTENT = 2;

    public static List<WinInfo> List()
    {
        var res = new List<WinInfo>();
        uint me = (uint)Process.GetCurrentProcess().Id;
        EnumWindows((h, l) =>
        {
            try
            {
                if (!IsWindowVisible(h)) return true;
                var sb = new StringBuilder(256);
                if (GetWindowText(h, sb, 256) == 0) return true;
                var title = sb.ToString();
                int cloaked; if (DwmGetWindowAttribute(h, DWMWA_CLOAKED, out cloaked, 4) == 0 && cloaked != 0) return true;
                int ex = GetWindowLong(h, GWL_EXSTYLE);
                if ((ex & WS_EX_TOOLWINDOW) != 0 && (ex & WS_EX_APPWINDOW) == 0) return true;
                if (GetWindow(h, GW_OWNER) != IntPtr.Zero && (ex & WS_EX_APPWINDOW) == 0) return true;
                var cls = new StringBuilder(128); GetClassName(h, cls, 128);
                var c = cls.ToString();
                if (c == "Progman" || c == "WorkerW" || c == "Shell_TrayWnd" || c == "Windows.UI.Core.CoreWindow") return true;
                uint pid; GetWindowThreadProcessId(h, out pid);
                if (pid == me) return true;
                string proc = ""; try { proc = Process.GetProcessById((int)pid).ProcessName; } catch { }
                res.Add(new WinInfo { Handle = h.ToInt64(), Title = title, Proc = proc, Minimized = IsIconic(h) });
            }
            catch { }
            return true;
        }, IntPtr.Zero);
        return res.Take(80).ToList();
    }

    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] static extern bool BringWindowToTop(IntPtr h);
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);

    /// <summary>Retângulo, em coordenadas da tela, que a imagem capturada cobre.</summary>
    public static Rectangle FrameRect(IntPtr h)
    {
        RECT fb;
        if (DwmGetWindowAttribute(h, DWMWA_EXTENDED_FRAME_BOUNDS, out fb, Marshal.SizeOf(typeof(RECT))) == 0 && fb.R > fb.L && fb.B > fb.T)
            return Rectangle.FromLTRB(fb.L, fb.T, fb.R, fb.B);
        RECT wr; GetWindowRect(h, out wr);
        return Rectangle.FromLTRB(wr.L, wr.T, wr.R, wr.B);
    }

    /// <summary>Traz a janela para frente (o Windows só deixa se simularmos uma tecla Alt antes).</summary>
    public static void Focus(IntPtr h)
    {
        if (GetForegroundWindow() == h) return;
        if (IsIconic(h)) ShowWindow(h, 9);
        keybd_event(0x12, 0, 0, UIntPtr.Zero); keybd_event(0x12, 0, 2, UIntPtr.Zero);
        BringWindowToTop(h); SetForegroundWindow(h);
    }

    /// <summary>Imagem atual da janela (reduzida se passar de maxW). Null se minimizada ou fechada.</summary>
    public static Bitmap Grab(IntPtr h, int maxW)
    {
        if (!IsWindow(h) || IsIconic(h)) return null;
        RECT wr; if (!GetWindowRect(h, out wr)) return null;
        int w = wr.R - wr.L, hh = wr.B - wr.T;
        if (w <= 0 || hh <= 0 || w > 8000 || hh > 8000) return null;
        var full = new Bitmap(w, hh, PixelFormat.Format32bppRgb);
        using (var g = Graphics.FromImage(full))
        {
            var hdc = g.GetHdc();
            bool ok;
            try { ok = PrintWindow(h, hdc, PW_RENDERFULLCONTENT); } finally { g.ReleaseHdc(hdc); }
            if (!ok) g.CopyFromScreen(wr.L, wr.T, 0, 0, new Size(w, hh));
        }
        // tira as margens invisíveis (sombra) do Windows 10/11
        Bitmap src = full;
        RECT fb;
        if (DwmGetWindowAttribute(h, DWMWA_EXTENDED_FRAME_BOUNDS, out fb, Marshal.SizeOf(typeof(RECT))) == 0)
        {
            var crop = Rectangle.Intersect(new Rectangle(0, 0, w, hh), Rectangle.FromLTRB(fb.L - wr.L, fb.T - wr.T, fb.R - wr.L, fb.B - wr.T));
            if (crop.Width > 8 && crop.Height > 8 && (crop.Width != w || crop.Height != hh))
            {
                src = full.Clone(crop, PixelFormat.Format32bppRgb);
                full.Dispose();
            }
        }
        if (src.Width <= maxW) return src;
        int nw = maxW, nh = Math.Max(1, src.Height * maxW / src.Width);
        var small = new Bitmap(nw, nh, PixelFormat.Format32bppRgb);
        using (var g = Graphics.FromImage(small)) { g.InterpolationMode = InterpolationMode.Bilinear; g.DrawImage(src, 0, 0, nw, nh); }
        src.Dispose();
        return small;
    }

    static long[] hashBuf = new long[0];

    /// <summary>Resumo rápido da imagem inteira, para não reenviar quadros iguais.</summary>
    public static ulong Hash(Bitmap b)
    {
        var d = b.LockBits(new Rectangle(0, 0, b.Width, b.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
        try
        {
            int bytes = d.Stride * b.Height, n = bytes / 8;
            if (hashBuf.Length < n) hashBuf = new long[n];
            Marshal.Copy(d.Scan0, hashBuf, 0, n);
            ulong h = 1469598103934665603UL;
            for (int i = 0; i < n; i++) { h ^= (ulong)hashBuf[i]; h *= 1099511628211UL; }
            return h;
        }
        finally { b.UnlockBits(d); }
    }

    static readonly ImageCodecInfo Jpeg = ImageCodecInfo.GetImageEncoders().First(c => c.FormatID == ImageFormat.Jpeg.Guid);

    public static byte[] ToJpeg(Bitmap b, long quality)
    {
        using (var ms = new MemoryStream())
        using (var ep = new EncoderParameters(1))
        {
            ep.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, quality);
            b.Save(ms, Jpeg, ep);
            return ms.ToArray();
        }
    }
}
