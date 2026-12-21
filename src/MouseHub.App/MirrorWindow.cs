using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Windows.Forms;

namespace MouseHub;

/// <summary>Janela flutuante que mostra (só visualização) uma janela de outro computador. Arraste, redimensione, deixe por cima.</summary>
sealed class MirrorWindow : Form
{
    sealed class Surface : Control
    {
        public Bitmap Img;
        public string Overlay = "Aguardando a imagem…";
        public Surface()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = Color.Black;
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; g.Clear(Color.Black);
            var img = Img;
            if (img != null)
            {
                float k = Math.Min((float)Width / img.Width, (float)Height / img.Height);
                int w = Math.Max(1, (int)(img.Width * k)), h = Math.Max(1, (int)(img.Height * k));
                g.InterpolationMode = InterpolationMode.HighQualityBilinear;
                g.DrawImage(img, (Width - w) / 2, (Height - h) / 2, w, h);
            }
            if (!string.IsNullOrEmpty(Overlay))
            {
                var r = new Rectangle(0, 0, Width, Height);
                using (var f = Theme.F(11f))
                {
                    if (img != null)
                    {
                        var sz = TextRenderer.MeasureText(Overlay, f);
                        var box = new Rectangle((Width - sz.Width) / 2 - 12, 10, sz.Width + 24, sz.Height + 12);
                        using (var br = new SolidBrush(Color.FromArgb(200, 20, 22, 28))) g.FillRectangle(br, box);
                        TextRenderer.DrawText(g, Overlay, f, box, Color.White, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                    }
                    else TextRenderer.DrawText(g, Overlay, f, r, Color.FromArgb(190, 195, 210), TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak);
                }
            }
        }
    }

    readonly MirrorService mirror;
    readonly int src, stream;
    readonly Surface surf = new Surface { Dock = DockStyle.Fill };
    readonly ContextMenuStrip menu = new ContextMenuStrip();
    readonly ToolStripMenuItem miTop, miBorder;
    bool sized, borderless;
    readonly Action<int, int, byte[]> onFrame;
    readonly Action<int, int, string> onStatus;

    public MirrorWindow(MirrorService m, int peerId, string peerName, int streamId, string title, bool topMost)
    {
        mirror = m; src = peerId; stream = streamId;
        Text = peerName + " — " + title;
        FormBorderStyle = FormBorderStyle.SizableToolWindow; ShowInTaskbar = true; TopMost = topMost;
        StartPosition = FormStartPosition.Manual; BackColor = Color.Black;
        AutoScaleMode = AutoScaleMode.None;
        ClientSize = new Size(Ui.S(640), Ui.S(400)); MinimumSize = new Size(Ui.S(200), Ui.S(120));
        var wa = Screen.PrimaryScreen.WorkingArea; Location = new Point(wa.Right - Width - Ui.S(40), wa.Top + Ui.S(60));
        Icon = Theme.AppIcon();
        Controls.Add(surf);

        miTop = new ToolStripMenuItem("Manter por cima") { Checked = topMost, CheckOnClick = true };
        miTop.CheckedChanged += (s, e) => TopMost = miTop.Checked;
        miBorder = new ToolStripMenuItem("Sem borda (duplo clique)");
        miBorder.Click += (s, e) => ToggleBorder();
        var miClose = new ToolStripMenuItem("Fechar o espelho");
        miClose.Click += (s, e) => Close();
        menu.Items.AddRange(new ToolStripItem[] { miTop, miBorder, new ToolStripSeparator(), miClose });
        surf.ContextMenuStrip = menu;
        surf.DoubleClick += (s, e) => ToggleBorder();

        onFrame = (s, st, jpeg) => { if (s == src && st == stream) Ui_(() => ShowFrame(jpeg)); };
        onStatus = (s, st, text) => { if (s == src && st == stream) Ui_(() => { surf.Overlay = text; surf.Invalidate(); }); };
        mirror.Frame += onFrame; mirror.Status += onStatus;
    }

    void Ui_(Action a)
    {
        if (IsDisposed || !IsHandleCreated) return;
        try { BeginInvoke(a); } catch { }
    }

    void ShowFrame(byte[] jpeg)
    {
        Bitmap bmp;
        try { using (var ms = new MemoryStream(jpeg)) using (var im = Image.FromStream(ms)) bmp = new Bitmap(im); }
        catch { return; }
        var old = surf.Img; surf.Img = bmp; surf.Overlay = "";
        if (!sized)
        {
            sized = true;
            var wa = Screen.FromControl(this).WorkingArea;
            float k = Math.Min(Math.Min(wa.Width * 0.6f / bmp.Width, wa.Height * 0.7f / bmp.Height), 1f);
            ClientSize = new Size(Math.Max(Ui.S(240), (int)(bmp.Width * k)), Math.Max(Ui.S(140), (int)(bmp.Height * k)));
        }
        surf.Invalidate();
        if (old != null) old.Dispose();
    }

    void ToggleBorder()
    {
        borderless = !borderless;
        FormBorderStyle = borderless ? FormBorderStyle.None : FormBorderStyle.SizableToolWindow;
        miBorder.Text = borderless ? "Com borda (duplo clique)" : "Sem borda (duplo clique)";
    }

    protected override void WndProc(ref Message m)
    {
        const int WM_NCHITTEST = 0x84, WM_NCLBUTTONDBLCLK = 0xA3, WM_NCRBUTTONUP = 0xA5;
        if (borderless)
        {
            if (m.Msg == WM_NCHITTEST)
            {
                var p = PointToClient(new Point((short)((long)m.LParam & 0xFFFF), (short)(((long)m.LParam >> 16) & 0xFFFF)));
                int e = Ui.S(8); bool l = p.X < e, r = p.X >= Width - e, t = p.Y < e, b = p.Y >= Height - e;
                int hit = t && l ? 13 : t && r ? 14 : b && l ? 16 : b && r ? 17 : l ? 10 : r ? 11 : t ? 12 : b ? 15 : 2; // HTCAPTION no corpo
                m.Result = (IntPtr)hit; return;
            }
            if (m.Msg == WM_NCLBUTTONDBLCLK) { ToggleBorder(); return; }
            if (m.Msg == WM_NCRBUTTONUP) { menu.Show(Cursor.Position); return; }
        }
        base.WndProc(ref m);
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        mirror.Frame -= onFrame; mirror.Status -= onStatus;
        mirror.Stop(src, stream);
        if (surf.Img != null) { surf.Img.Dispose(); surf.Img = null; }
        base.OnFormClosed(e);
    }
}
