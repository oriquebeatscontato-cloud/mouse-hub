using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

namespace MouseHub;

/// <summary>Janela "Compartilhar": interruptor, destino, texto copiado e arquivos (botão ou arrastar e soltar).</summary>
sealed class ShareForm : Form
{
    sealed class PeerItem
    {
        public Peer P;
        public override string ToString() { return P.Name + (P.Id == 0 ? "  (principal)" : ""); }
    }

    sealed class DropZone : Control
    {
        public bool Hot;
        public DropZone()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; Theme.Smooth(g);
            g.Clear(Parent.BackColor);
            var r = new RectangleF(1, 1, Width - 3, Height - 3);
            using (var path = Theme.Round(r, Ui.S(12)))
            {
                using (var br = new SolidBrush(Hot ? Theme.AccentDim : Theme.Panel)) g.FillPath(br, path);
                using (var pen = new Pen(Enabled ? (Hot ? Theme.Accent : Theme.Border) : Theme.Border, 1.5f) { DashStyle = DashStyle.Dash }) g.DrawPath(pen, path);
            }
            TextRenderer.DrawText(g, Text, Font, ClientRectangle, Enabled ? Theme.Muted : Color.FromArgb(90, 96, 110),
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak);
        }
    }

    readonly ShareService svc;
    readonly Config cfg;
    readonly CheckBox chk = new CheckBox();
    readonly ComboBox cmb = new ComboBox();
    readonly Label lblTitle = new Label(), lblSub = new Label(), lblTo = new Label(), lblProg = new Label(), lblHot = new Label();
    readonly UiButton btnText = new UiButton { Text = "Enviar texto copiado", Kind = BtnKind.Primary };
    readonly UiButton btnPull = new UiButton { Text = "Trazer texto de lá", Kind = BtnKind.Secondary };
    readonly UiButton btnFile = new UiButton { Text = "Enviar arquivo…", Kind = BtnKind.Secondary };
    readonly UiButton btnFolder = new UiButton { Text = "Abrir pasta recebidos", Kind = BtnKind.Ghost, Font = Theme.F(9f) };
    readonly UiButton btnCancel = new UiButton { Text = "Cancelar", Kind = BtnKind.Danger, Visible = false };
    readonly DropZone drop = new DropZone { Text = "Solte aqui os arquivos para enviar", Font = Theme.F(10f), AllowDrop = true };
    readonly ListBox log = new ListBox();
    readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer { Interval = 1500 };
    readonly Action<string> onInfo, onProg;
    readonly MainForm main;

    public ShareForm(MainForm m, ShareService s, string hotkeyHint)
    {
        main = m; svc = s; cfg = m.Cfg;
        Text = "Compartilhar texto e arquivos";
        FormBorderStyle = FormBorderStyle.FixedDialog; MaximizeBox = false; MinimizeBox = false; ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent; BackColor = Theme.Bg; ForeColor = Theme.Text; Font = Theme.F(10f);
        AutoScaleMode = AutoScaleMode.None; AllowDrop = true;
        ClientSize = new Size(Ui.S(540), Ui.S(640));
        Icon = Theme.AppIcon();

        lblTitle.Text = "Compartilhar texto e arquivos"; lblTitle.Font = Theme.F(15f, FontStyle.Bold); lblTitle.ForeColor = Theme.Text; lblTitle.AutoSize = false;
        chk.Text = "Ligar o compartilhamento neste computador"; chk.Font = Theme.F(10.5f, FontStyle.Bold); chk.ForeColor = Theme.Text;
        chk.FlatStyle = FlatStyle.Flat; chk.Checked = svc.Enabled; chk.AutoSize = false; chk.Cursor = Cursors.Hand;
        lblSub.Text = "Fica desligado por padrão. Nada é enviado sem você pedir, e cada arquivo recebido precisa da sua confirmação. Para trocar com outra máquina, ela também precisa estar com o compartilhamento ligado.";
        lblSub.Font = Theme.F(9f); lblSub.ForeColor = Theme.Muted; lblSub.AutoSize = false;
        lblTo.Text = "ENVIAR PARA"; lblTo.Font = Theme.F(8.5f, FontStyle.Bold); lblTo.ForeColor = Theme.Muted; lblTo.AutoSize = true;
        cmb.DropDownStyle = ComboBoxStyle.DropDownList; cmb.FlatStyle = FlatStyle.Flat; cmb.BackColor = Theme.Panel2; cmb.ForeColor = Theme.Text; cmb.Font = Theme.F(11f);
        lblProg.Font = Theme.F(9.5f); lblProg.ForeColor = Theme.Accent; lblProg.AutoSize = false; lblProg.Text = "";
        lblHot.Text = hotkeyHint ?? ""; lblHot.Font = Theme.F(9f); lblHot.ForeColor = Theme.Muted; lblHot.AutoSize = false;
        log.BackColor = Theme.Panel; log.ForeColor = Theme.Muted; log.BorderStyle = BorderStyle.None; log.Font = Theme.F(9f); log.HorizontalScrollbar = true; log.IntegralHeight = false;

        Controls.AddRange(new Control[] { lblTitle, chk, lblSub, lblTo, cmb, btnText, btnPull, btnFile, drop, lblProg, btnCancel, log, lblHot, btnFolder });

        chk.CheckedChanged += (s, e) => { svc.Enabled = chk.Checked; cfg.Share = chk.Checked; cfg.Save(); UpdateState(); };
        btnText.Click += (s, e) => { var d = Dest(); if (d != null) svc.SendText(d.Id, main.GetClip()); };
        btnPull.Click += (s, e) => { var d = Dest(); if (d != null) svc.RequestText(d.Id); };
        btnFile.Click += (s, e) => PickFiles();
        btnFolder.Click += (s, e) => OpenFolder();
        btnCancel.Click += (s, e) => svc.CancelAll();
        DragEnter += OnDragEnter; DragLeave += (s, e) => SetHot(false); DragDrop += OnDrop;
        drop.DragEnter += OnDragEnter; drop.DragLeave += (s, e) => SetHot(false); drop.DragDrop += OnDrop;

        lock (svc.History) foreach (var l in svc.History) log.Items.Add(l);
        if (log.Items.Count > 0) log.TopIndex = log.Items.Count - 1;
        onInfo = t => Ui_(() => { log.Items.Add(DateTime.Now.ToString("HH:mm") + "  " + t); log.TopIndex = log.Items.Count - 1; });
        onProg = t => Ui_(() => { lblProg.Text = t; btnCancel.Visible = t.Length > 0; });
        svc.Info += onInfo; svc.Progress += onProg;

        timer.Tick += (s, e) => RefreshPeers();
        timer.Start();
        RefreshPeers();
        UpdateState();
        Layout_();
    }

    void Ui_(Action a)
    {
        if (IsDisposed || !IsHandleCreated) return;
        try { BeginInvoke(a); } catch { }
    }

    Peer Dest()
    {
        var it = cmb.SelectedItem as PeerItem;
        if (it == null) { svc.Say("Nenhuma máquina para enviar. Espere alguém conectar."); return null; }
        return it.P;
    }

    void RefreshPeers()
    {
        var peers = svc.GetPeers().OrderBy(p => p.Id).ToList();
        var cur = cmb.SelectedItem as PeerItem;
        var sig = string.Join(",", peers.Select(p => p.Id + ":" + p.Name));
        var old = string.Join(",", cmb.Items.Cast<PeerItem>().Select(p => p.P.Id + ":" + p.P.Name));
        if (sig != old)
        {
            cmb.Items.Clear();
            foreach (var p in peers) cmb.Items.Add(new PeerItem { P = p });
            int idx = cur == null ? -1 : peers.FindIndex(p => p.Id == cur.P.Id);
            cmb.SelectedIndex = idx >= 0 ? idx : (cmb.Items.Count > 0 ? 0 : -1);
        }
        UpdateState();
    }

    void UpdateState()
    {
        bool on = chk.Checked, has = cmb.Items.Count > 0;
        btnText.Enabled = btnPull.Enabled = btnFile.Enabled = drop.Enabled = on && has;
        cmb.Enabled = on && has;
        drop.Invalidate();
    }

    void PickFiles()
    {
        var d = Dest(); if (d == null) return;
        using (var dlg = new OpenFileDialog { Title = "Enviar para " + d.Name, Multiselect = true, CheckFileExists = true })
            if (dlg.ShowDialog(this) == DialogResult.OK) svc.SendFiles(d.Id, dlg.FileNames);
    }

    void OpenFolder()
    {
        try { System.IO.Directory.CreateDirectory(svc.SaveDir); Process.Start("explorer.exe", "\"" + svc.SaveDir + "\""); } catch { }
    }

    void SetHot(bool h) { drop.Hot = h; drop.Invalidate(); }

    void OnDragEnter(object s, DragEventArgs e)
    {
        bool ok = chk.Checked && cmb.Items.Count > 0 && e.Data.GetDataPresent(DataFormats.FileDrop);
        e.Effect = ok ? DragDropEffects.Copy : DragDropEffects.None;
        SetHot(ok);
    }

    void OnDrop(object s, DragEventArgs e)
    {
        SetHot(false);
        if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
        var d = Dest(); if (d == null) return;
        var files = (string[])e.Data.GetData(DataFormats.FileDrop);
        svc.SendFiles(d.Id, files);
    }

    protected override void OnLayout(LayoutEventArgs e) { base.OnLayout(e); Layout_(); }

    void Layout_()
    {
        int p = Ui.S(24), w = ClientSize.Width - 2 * p, y = Ui.S(20);
        lblTitle.SetBounds(p, y, w, Ui.S(34)); y += Ui.S(44);
        chk.SetBounds(p, y, w, Ui.S(28)); y += Ui.S(32);
        lblSub.SetBounds(p, y, w, Ui.S(54)); y += Ui.S(64);
        lblTo.Location = new Point(p, y); y += Ui.S(22);
        cmb.SetBounds(p, y, w, Ui.S(32)); y += Ui.S(44);
        int bw = (w - Ui.S(24)) / 3;
        btnText.SetBounds(p, y, bw + Ui.S(16), Ui.S(42));
        btnPull.SetBounds(p + bw + Ui.S(28), y, bw, Ui.S(42));
        btnFile.SetBounds(p + 2 * bw + Ui.S(40) - Ui.S(0), y, w - (2 * bw + Ui.S(40)) - Ui.S(0) + Ui.S(0), Ui.S(42)); y += Ui.S(54);
        drop.SetBounds(p, y, w, Ui.S(86)); y += Ui.S(98);
        lblProg.SetBounds(p, y, w - Ui.S(104), Ui.S(24));
        btnCancel.SetBounds(p + w - Ui.S(96), y - Ui.S(4), Ui.S(96), Ui.S(32)); y += Ui.S(32);
        int hotH = lblHot.Text.Length > 0 ? Ui.S(44) : 0;
        int bottom = ClientSize.Height - p;
        btnFolder.SetBounds(p - Ui.S(8), bottom - Ui.S(30), Ui.S(200), Ui.S(30));
        if (hotH > 0) lblHot.SetBounds(p, bottom - Ui.S(30) - Ui.S(8) - hotH, w, hotH);
        log.SetBounds(p, y, w, Math.Max(Ui.S(60), bottom - Ui.S(30) - Ui.S(10) - hotH - Ui.S(8) - y));
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { timer.Stop(); timer.Dispose(); svc.Info -= onInfo; svc.Progress -= onProg; }
        base.Dispose(disposing);
    }
}
