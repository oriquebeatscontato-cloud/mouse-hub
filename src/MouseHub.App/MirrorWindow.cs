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
        public bool Ctl;
        public string Banner = "";
        public Rectangle ImgRect()
        {
            var img = Img; if (img == null) return Rectangle.Empty;
            float k = Math.Min((float)Width / img.Width, (float)Height / img.Height);
            int w = Math.Max(1, (int)(img.Width * k)), h = Math.Max(1, (int)(img.Height * k));
            return new Rectangle((Width - w) / 2, (Height - h) / 2, w, h);
        }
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
            if (!Ctl && !string.IsNullOrEmpty(Banner))
            {
                using (var f = Theme.F(9f, FontStyle.Bold))
                {
                    var sz = TextRenderer.MeasureText(Banner, f);
                    var box = new Rectangle(6, Height - sz.Height - 12, Math.Min(Width - 12, sz.Width + 14), sz.Height + 6);
                    using (var br = new SolidBrush(Color.FromArgb(215, 60, 64, 80))) g.FillRectangle(br, box);
                    TextRenderer.DrawText(g, Banner, f, box, Color.White, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
                }
            }
            if (Ctl)
            {
                using (var f = Theme.F(9f, FontStyle.Bold))
                {
                    const string t = "INTERAGINDO COM A JANELA DE LÁ · Ctrl+Shift+F9 desliga (para mover a janela)";
                    var sz = TextRenderer.MeasureText(t, f);
                    var box = new Rectangle(6, Height - sz.Height - 12, sz.Width + 14, sz.Height + 6);
                    using (var br = new SolidBrush(Color.FromArgb(215, 200, 120, 20))) g.FillRectangle(br, box);
                    TextRenderer.DrawText(g, t, f, box, Color.White, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                }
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
    readonly ToolStripMenuItem miTop, miBorder, miCtl;
    bool ctl, userOff;
    readonly System.Collections.Generic.HashSet<int> heldKeys = new System.Collections.Generic.HashSet<int>();
    readonly System.Collections.Generic.HashSet<int> heldBtns = new System.Collections.Generic.HashSet<int>();
    readonly System.Diagnostics.Stopwatch moveClock = System.Diagnostics.Stopwatch.StartNew();
    int lastNx = -1, lastNy = -1;
    readonly string baseTitle;
    bool sized, borderless;
    readonly Action<int, int, byte[]> onFrame;
    readonly Action<int, int, string> onStatus;

    public MirrorWindow(MirrorService m, int peerId, string peerName, int streamId, string title, bool topMost)
    {
        mirror = m; src = peerId; stream = streamId;
        Text = baseTitle = peerName + " — " + title;
        FormBorderStyle = FormBorderStyle.Sizable; MaximizeBox = true; MinimizeBox = true; ShowInTaskbar = true; TopMost = topMost;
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
        miCtl = new ToolStripMenuItem("Controlar a janela (mouse e teclado)  Ctrl+Shift+F9");
        miCtl.Click += (s, e) => SetControl(!ctl, true);
        var miClose = new ToolStripMenuItem("Fechar o espelho");
        miClose.Click += (s, e) => Close();
        menu.Items.AddRange(new ToolStripItem[] { miCtl, miTop, miBorder, new ToolStripSeparator(), miClose });
        surf.ContextMenuStrip = menu;
        surf.DoubleClick += (s, e) => { if (!ctl) ToggleBorder(); };
        surf.MouseDown += (s, e) => { if (ctl) { surf.Focus(); Btn(e, true); } };
        surf.MouseUp += (s, e) => { if (ctl) Btn(e, false); };
        surf.MouseMove += (s, e) => { if (ctl && moveClock.ElapsedMilliseconds >= 25) Move(e.Location); };
        surf.MouseWheel += (s, e) => { if (ctl) Wheel(e); };
        Deactivate += (s, e) => ReleaseAll();

        onFrame = (s, st, jpeg) => { if (s == src && st == stream) Ui_(() => ShowFrame(jpeg)); };
        onStatus = (s, st, text) => { if (s == src && st == stream) Ui_(() => { if (text.StartsWith("#ctl=")) RemoteCtl(text == "#ctl=1"); else { surf.Overlay = text; surf.Invalidate(); } }); };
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

    bool Map(Point p, out int nx, out int ny)
    {
        var r = surf.ImgRect(); nx = ny = 0;
        if (r.IsEmpty) return false;
        nx = Math.Max(0, Math.Min(10000, (int)((long)(p.X - r.X) * 10000 / Math.Max(1, r.Width))));
        ny = Math.Max(0, Math.Min(10000, (int)((long)(p.Y - r.Y) * 10000 / Math.Max(1, r.Height))));
        return true;
    }

    void Move(Point p)
    {
        int nx, ny; if (!Map(p, out nx, out ny)) return;
        if (nx == lastNx && ny == lastNy) return;
        lastNx = nx; lastNy = ny; moveClock.Restart();
        mirror.SendInput(src, stream, 0, nx, ny, 0);
    }

    static int BtnId(MouseButtons b) { return b == MouseButtons.Right ? 1 : b == MouseButtons.Middle ? 2 : b == MouseButtons.Left ? 0 : -1; }

    void Btn(MouseEventArgs e, bool down)
    {
        int id = BtnId(e.Button), nx, ny; if (id < 0 || !Map(e.Location, out nx, out ny)) return;
        if (down) heldBtns.Add(id); else if (!heldBtns.Remove(id)) return;
        lastNx = nx; lastNy = ny;
        mirror.SendInput(src, stream, (byte)(down ? 1 : 2), nx, ny, id);
    }

    void Wheel(MouseEventArgs e)
    {
        int nx, ny; if (!Map(e.Location, out nx, out ny)) return;
        mirror.SendInput(src, stream, 3, nx, ny, e.Delta);
    }

    void ReleaseAll()
    {
        foreach (var k in new System.Collections.Generic.List<int>(heldKeys)) mirror.SendInput(src, stream, 4, k & 0xFF, (k >> 8) & 0xFF, (k >> 16) & 3 | 2);
        heldKeys.Clear();
        foreach (var b in new System.Collections.Generic.List<int>(heldBtns)) mirror.SendInput(src, stream, 2, Math.Max(0, lastNx), Math.Max(0, lastNy), b);
        heldBtns.Clear();
    }

    // O outro computador informa se permite interagir: se sim, o controle liga sozinho (a menos que você o tenha desligado).
    void RemoteCtl(bool allowed)
    {
        surf.Banner = allowed ? "" : "SÓ VISUALIZAÇÃO · no outro computador, ligue Compartilhar → Janelas → “Permitir também que controlem”";
        if (allowed && !userOff && !ctl) SetControl(true, false);
        else if (!allowed && ctl) SetControl(false, false);
        surf.Invalidate();
    }

    void SetControl(bool on, bool byUser)
    {
        if (byUser) userOff = !on;
        if (on == ctl) return;
        if (!on) ReleaseAll();
        ctl = on; surf.Ctl = on; miCtl.Checked = on;
        Text = baseTitle + (on ? "  [controle]" : "");
        surf.Cursor = on ? Cursors.Cross : Cursors.Default;
        surf.Invalidate();
    }

    // Com o controle ligado, as teclas vão para a janela de lá (exceto Ctrl+Shift+F9, que liga/desliga, e Alt+F4).
    public override bool PreProcessMessage(ref Message msg)
    {
        const int WM_KEYDOWN = 0x100, WM_KEYUP = 0x101, WM_CHAR = 0x102, WM_SYSKEYDOWN = 0x104, WM_SYSKEYUP = 0x105, WM_SYSCHAR = 0x106;
        if (msg.Msg >= WM_KEYDOWN && msg.Msg <= WM_SYSCHAR)
        {
            bool down = msg.Msg == WM_KEYDOWN || msg.Msg == WM_SYSKEYDOWN, up = msg.Msg == WM_KEYUP || msg.Msg == WM_SYSKEYUP;
            int vk = (int)((long)msg.WParam & 0xFF);
            if (down && vk == 0x78 && ModifierKeys.HasFlag(Keys.Control) && ModifierKeys.HasFlag(Keys.Shift)) { SetControl(!ctl, true); return true; }
            if (ctl)
            {
                if (down && vk == 0x73 && ModifierKeys.HasFlag(Keys.Alt)) return base.PreProcessMessage(ref msg);   // Alt+F4 fecha o espelho
                if (down || up)
                {
                    long lp = (long)msg.LParam; int scan = (int)((lp >> 16) & 0xFF), ext = (int)((lp >> 24) & 1);
                    int key = vk | (scan << 8) | (ext << 16);
                    if (down) heldKeys.Add(key); else heldKeys.Remove(key);
                    mirror.SendInput(src, stream, 4, vk, scan, ext | (up ? 2 : 0));
                }
                return true;
            }
        }
        return base.PreProcessMessage(ref msg);
    }

    void ToggleBorder()
    {
        borderless = !borderless;
        FormBorderStyle = borderless ? FormBorderStyle.None : FormBorderStyle.Sizable;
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
                int hit = t && l ? 13 : t && r ? 14 : b && l ? 16 : b && r ? 17 : l ? 10 : r ? 11 : t ? 12 : b ? 15 : (ctl ? 1 : 2); // corpo: arrastar (ou clicar, com o controle ligado)
                m.Result = (IntPtr)hit; return;
            }
            if (m.Msg == WM_NCLBUTTONDBLCLK && !ctl) { ToggleBorder(); return; }
            if (m.Msg == WM_NCRBUTTONUP && !ctl) { menu.Show(Cursor.Position); return; }
        }
        base.WndProc(ref m);
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        ReleaseAll();
        mirror.Frame -= onFrame; mirror.Status -= onStatus;
        mirror.Stop(src, stream);
        if (surf.Img != null) { surf.Img.Dispose(); surf.Img = null; }
        base.OnFormClosed(e);
    }
}
