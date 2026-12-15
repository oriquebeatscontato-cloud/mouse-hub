using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Windows.Forms;

namespace MouseHub;

static class Theme
{
    public static readonly Color Bg = Color.FromArgb(15, 17, 21);
    public static readonly Color Panel = Color.FromArgb(24, 27, 34);
    public static readonly Color Panel2 = Color.FromArgb(32, 36, 45);
    public static readonly Color Border = Color.FromArgb(46, 51, 62);
    public static readonly Color Text = Color.FromArgb(232, 234, 240);
    public static readonly Color Muted = Color.FromArgb(139, 147, 165);
    public static readonly Color Accent = Color.FromArgb(79, 140, 255);
    public static readonly Color AccentHi = Color.FromArgb(108, 162, 255);
    public static readonly Color AccentDim = Color.FromArgb(30, 44, 78);
    public static readonly Color Ok = Color.FromArgb(61, 214, 140);
    public static readonly Color Warn = Color.FromArgb(255, 184, 77);
    public static readonly Color Danger = Color.FromArgb(255, 92, 108);

    public static Font F(float pt, FontStyle st = FontStyle.Regular) { return new Font("Segoe UI", pt, st, GraphicsUnit.Point); }
    public static Font Mono(float pt, FontStyle st = FontStyle.Bold) { return new Font("Consolas", pt, st, GraphicsUnit.Point); }

    public static GraphicsPath Round(RectangleF r, float rad)
    {
        var p = new GraphicsPath();
        float d = Math.Min(rad * 2, Math.Min(r.Width, r.Height));
        if (d <= 0) { p.AddRectangle(r); return p; }
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    public static void Smooth(Graphics g)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
    }

    public static Bitmap AppBitmap(int size)
    {
        var bmp = new Bitmap(size, size);
        using (var g = Graphics.FromImage(bmp))
        {
            Smooth(g);
            Icons.Logo(g, new Rectangle(0, 0, size, size));
        }
        return bmp;
    }

    public static Icon AppIcon()
    {
        using (var bmp = AppBitmap(32))
        {
            var h = bmp.GetHicon();
            return Icon.FromHandle(h);
        }
    }
}

static class Icons
{
    public static void Logo(Graphics g, Rectangle r)
    {
        using (var path = Theme.Round(r, r.Width * 0.28f))
        using (var br = new LinearGradientBrush(r, Theme.AccentHi, Color.FromArgb(70, 100, 230), 55f))
            g.FillPath(br, path);
        float w = r.Width, x = r.X, y = r.Y;
        var body = new RectangleF(x + w * 0.33f, y + w * 0.2f, w * 0.34f, w * 0.6f);
        using (var path = Theme.Round(body, w * 0.17f))
        using (var pen = new Pen(Color.White, Math.Max(1.5f, w * 0.07f)))
        {
            g.DrawPath(pen, path);
            g.DrawLine(pen, x + w * 0.5f, y + w * 0.2f, x + w * 0.5f, y + w * 0.43f);
        }
    }

    public static void Mouse(Graphics g, Rectangle r, Color c)
    {
        float w = r.Width * 0.46f, h = r.Height;
        var body = new RectangleF(r.X + (r.Width - w) / 2, r.Y, w, h);
        using (var pen = new Pen(c, 2.5f))
        using (var path = Theme.Round(body, w / 2))
        {
            g.DrawPath(pen, path);
            g.DrawLine(pen, body.X + w / 2, body.Y, body.X + w / 2, body.Y + h * 0.38f);
            g.DrawLine(pen, body.X, body.Y + h * 0.38f, body.Right, body.Y + h * 0.38f);
        }
    }

    public static void Monitor(Graphics g, Rectangle r, Color c)
    {
        using (var pen = new Pen(c, 2.5f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
        {
            var scr = new RectangleF(r.X, r.Y, r.Width, r.Height * 0.72f);
            using (var path = Theme.Round(scr, 5)) g.DrawPath(pen, path);
            float cx = r.X + r.Width / 2f;
            g.DrawLine(pen, cx, scr.Bottom, cx, r.Bottom - 3);
            g.DrawLine(pen, cx - r.Width * 0.18f, r.Bottom - 2, cx + r.Width * 0.18f, r.Bottom - 2);
        }
    }
}

/// <summary>Escala em pixels conforme o zoom do Windows (100% = 1.0).</summary>
static class Ui
{
    public static float K = 1f;
    public static int S(int v) { return (int)Math.Round(v * K); }
}
