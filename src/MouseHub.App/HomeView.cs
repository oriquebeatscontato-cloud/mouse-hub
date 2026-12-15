using System;
using System.Drawing;
using System.Windows.Forms;

namespace MouseHub;

sealed class IconBadge : Control
{
    public bool Monitor;
    public IconBadge()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics; Theme.Smooth(g);
        g.Clear(Parent != null ? Parent.BackColor : Theme.Panel);
        using (var path = Theme.Round(new RectangleF(0, 0, Width - 1, Height - 1), 16))
        using (var br = new SolidBrush(Theme.AccentDim)) g.FillPath(br, path);
        var inner = new Rectangle(Width / 4, Height / 5, Width / 2, Height * 3 / 5);
        if (Monitor) Icons.Monitor(g, new Rectangle(Width / 5, Height / 4, Width * 3 / 5, Height / 2), Theme.AccentHi);
        else Icons.Mouse(g, inner, Theme.AccentHi);
    }
}

sealed class HomeView : Control
{
    readonly MainForm main;
    readonly Label heading = new Label(), sub = new Label();
    readonly Card cHost = new Card(), cJoin = new Card();
    readonly Label lblVer = new Label();
    Action onUpdate;

    public HomeView(MainForm m)
    {
        main = m; BackColor = Theme.Bg;
        heading.Text = "O que você quer fazer?"; heading.Font = Theme.F(20f, FontStyle.Bold); heading.ForeColor = Theme.Text;
        heading.TextAlign = ContentAlignment.MiddleCenter; heading.BackColor = Theme.Bg;
        sub.Text = "Use um único mouse e teclado em vários computadores, em tempo real."; sub.Font = Theme.F(10.5f);
        sub.ForeColor = Theme.Muted; sub.TextAlign = ContentAlignment.MiddleCenter; sub.BackColor = Theme.Bg;
        Controls.Add(heading); Controls.Add(sub);
        lblVer.Font = Theme.F(9f); lblVer.ForeColor = Theme.Muted; lblVer.BackColor = Theme.Bg; lblVer.TextAlign = ContentAlignment.MiddleCenter; lblVer.AutoSize = false;
        lblVer.Text = Updater.StatusText(); Controls.Add(lblVer);
        onUpdate = () => { if (IsHandleCreated && !IsDisposed) try { BeginInvoke(new Action(() => lblVer.Text = Updater.StatusText())); } catch { } };
        Updater.Changed += onUpdate;
        Build(cHost, false, "Iniciar uma sessão", "Este computador tem o mouse e o teclado. Os outros se conectam a ele pelo código da sessão.", "Iniciar sessão", true, m.ShowHost);
        Build(cJoin, true, "Entrar em uma sessão", "Este computador será controlado pelo mouse e teclado de outro. Basta digitar o código.", "Entrar com código", false, m.ShowJoin);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && onUpdate != null) Updater.Changed -= onUpdate;
        base.Dispose(disposing);
    }

    void Build(Card card, bool monitor, string title, string desc, string btn, bool primary, Action click)
    {
        var icon = new IconBadge { Monitor = monitor };
        var t = new Label { Text = title, Font = Theme.F(15f, FontStyle.Bold), ForeColor = Theme.Text, BackColor = Theme.Panel, AutoSize = false };
        var d = new Label { Text = desc, Font = Theme.F(10f), ForeColor = Theme.Muted, BackColor = Theme.Panel, AutoSize = false };
        var b = new UiButton { Text = btn, Kind = primary ? BtnKind.Primary : BtnKind.Secondary };
        b.Click += (s, e) => click();
        card.Tag = new Control[] { icon, t, d, b };
        card.Controls.AddRange(new Control[] { icon, t, d, b });
        Controls.Add(card);
    }

    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        int cw = Ui.S(390), ch = Ui.S(300), gap = Ui.S(28);
        int total = cw * 2 + gap;
        int x0 = Math.Max(Ui.S(16), (Width - total) / 2), y0 = Math.Max(Ui.S(120), (Height - ch) / 2 + Ui.S(30));
        lblVer.SetBounds(0, Height - Ui.S(40), Width, Ui.S(24));
        heading.SetBounds(0, y0 - Ui.S(110), Width, Ui.S(44));
        sub.SetBounds(0, y0 - Ui.S(62), Width, Ui.S(28));
        Place(cHost, x0, y0, cw, ch);
        Place(cJoin, x0 + cw + gap, y0, cw, ch);
    }

    void Place(Card c, int x, int y, int w, int h)
    {
        c.SetBounds(x, y, w, h);
        var k = c.Tag as Control[];
        if (k == null) return; int p = Ui.S(30);
        k[0].SetBounds(p, p, Ui.S(64), Ui.S(64));
        k[1].SetBounds(p, Ui.S(110), w - 2 * p, Ui.S(34));
        k[2].SetBounds(p, Ui.S(148), w - 2 * p, Ui.S(80));
        k[3].SetBounds(p, h - p - Ui.S(46), w - 2 * p, Ui.S(46));
    }
}
