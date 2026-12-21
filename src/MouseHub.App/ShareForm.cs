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
    readonly AudioService audio;
    readonly Config cfg;
    readonly Panel pnlFiles = new Panel { BackColor = Theme.Bg }, pnlAudio = new Panel { BackColor = Theme.Bg, Visible = false };
    readonly UiButton tabFiles = new UiButton { Text = "Texto e arquivos", Kind = BtnKind.Primary };
    readonly UiButton tabAudio = new UiButton { Text = "Áudio", Kind = BtnKind.Secondary };
    readonly UiButton tabWin = new UiButton { Text = "Janelas", Kind = BtnKind.Secondary };
    readonly MirrorService mirror;
    readonly Panel pnlWin = new Panel { BackColor = Theme.Bg, Visible = false };
    readonly CheckBox chkAllowWin = new CheckBox(), chkTop = new CheckBox(), chkAllowCtl = new CheckBox();
    readonly ComboBox cmbWin = new ComboBox();
    readonly ListBox lstWin = new ListBox();
    readonly UiButton btnWinList = new UiButton { Text = "Ver janelas", Kind = BtnKind.Secondary };
    readonly UiButton btnWinOpen = new UiButton { Text = "Espelhar esta janela", Kind = BtnKind.Primary };
    readonly Label lblWinAllowT = new Label(), lblWinInfo = new Label(), lblWinViewT = new Label(), lblWinNote = new Label();
    readonly CheckBox chkSend = new CheckBox(), chkSink = new CheckBox();
    readonly ComboBox cmbDev = new ComboBox();
    readonly TrackBar trkVol = new TrackBar { Minimum = 0, Maximum = 150, TickStyle = TickStyle.None, BackColor = Theme.Bg };
    readonly Label lblSendT = new Label(), lblSendInfo = new Label(), lblSinkT = new Label(), lblVolT = new Label(), lblSrc = new Label(), lblAudNote = new Label();
    bool syncing;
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

    public ShareForm(MainForm m, ShareService s, AudioService a, MirrorService mi, string hotkeyHint)
    {
        main = m; svc = s; audio = a; mirror = mi; cfg = m.Cfg;
        Text = "Compartilhar";
        FormBorderStyle = FormBorderStyle.FixedDialog; MaximizeBox = false; MinimizeBox = false; ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent; BackColor = Theme.Bg; ForeColor = Theme.Text; Font = Theme.F(10f);
        AutoScaleMode = AutoScaleMode.None; AllowDrop = true;
        ClientSize = new Size(Ui.S(540), Ui.S(700));
        Icon = Theme.AppIcon();

        lblTitle.Text = "Compartilhar"; lblTitle.Font = Theme.F(15f, FontStyle.Bold); lblTitle.ForeColor = Theme.Text; lblTitle.AutoSize = false;
        chk.Text = "Ligar o compartilhamento neste computador"; chk.Font = Theme.F(10.5f, FontStyle.Bold); chk.ForeColor = Theme.Text;
        chk.FlatStyle = FlatStyle.Flat; chk.Checked = svc.Enabled; chk.AutoSize = false; chk.Cursor = Cursors.Hand;
        lblSub.Text = "Fica desligado por padrão. Nada é enviado sem você pedir, e cada arquivo recebido precisa da sua confirmação. Para trocar com outra máquina, ela também precisa estar com o compartilhamento ligado.";
        lblSub.Font = Theme.F(9f); lblSub.ForeColor = Theme.Muted; lblSub.AutoSize = false;
        lblTo.Text = "ENVIAR PARA"; lblTo.Font = Theme.F(8.5f, FontStyle.Bold); lblTo.ForeColor = Theme.Muted; lblTo.AutoSize = true;
        cmb.DropDownStyle = ComboBoxStyle.DropDownList; cmb.FlatStyle = FlatStyle.Flat; cmb.BackColor = Theme.Panel2; cmb.ForeColor = Theme.Text; cmb.Font = Theme.F(11f);
        lblProg.Font = Theme.F(9.5f); lblProg.ForeColor = Theme.Accent; lblProg.AutoSize = false; lblProg.Text = "";
        lblHot.Text = hotkeyHint ?? ""; lblHot.Font = Theme.F(9f); lblHot.ForeColor = Theme.Muted; lblHot.AutoSize = false;
        log.BackColor = Theme.Panel; log.ForeColor = Theme.Muted; log.BorderStyle = BorderStyle.None; log.Font = Theme.F(9f); log.HorizontalScrollbar = true; log.IntegralHeight = false;

        pnlFiles.Controls.AddRange(new Control[] { chk, lblSub, lblTo, cmb, btnText, btnPull, btnFile, drop, lblProg, btnCancel });
        BuildAudioTab();
        BuildWinTab();
        Dark(cmb); Dark(cmbDev); Dark(cmbWin);
        Controls.AddRange(new Control[] { lblTitle, tabFiles, tabAudio, tabWin, pnlFiles, pnlAudio, pnlWin, log, lblHot, btnFolder });
        tabFiles.Click += (s2, e2) => ShowTab(0);
        tabAudio.Click += (s2, e2) => ShowTab(1);
        tabWin.Click += (s2, e2) => ShowTab(2);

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

        timer.Tick += (s, e) => { RefreshPeers(); if (pnlAudio.Visible) RefreshAudio(); };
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
        var curW = cmbWin.SelectedItem as PeerItem;
        var oldW = string.Join(",", cmbWin.Items.Cast<PeerItem>().Select(x => x.P.Id + ":" + x.P.Name));
        if (sig != oldW)
        {
            cmbWin.Items.Clear();
            foreach (var pr in peers) cmbWin.Items.Add(new PeerItem { P = pr });
            int iw = curW == null ? -1 : peers.FindIndex(x => x.Id == curW.P.Id);
            cmbWin.SelectedIndex = iw >= 0 ? iw : (cmbWin.Items.Count > 0 ? 0 : -1);
            RefreshWin();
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

    static void Dark(ComboBox c)
    {
        c.DrawMode = DrawMode.OwnerDrawFixed; c.ItemHeight = Ui.S(24);
        c.DrawItem += (s, e) =>
        {
            if (e.Index < 0) return;
            bool hot = (e.State & DrawItemState.Selected) != 0 && (e.State & DrawItemState.ComboBoxEdit) == 0;
            using (var br = new SolidBrush(hot ? Theme.AccentDim : Theme.Panel2)) e.Graphics.FillRectangle(br, e.Bounds);
            var r = new Rectangle(e.Bounds.X + Ui.S(6), e.Bounds.Y, e.Bounds.Width - Ui.S(8), e.Bounds.Height);
            TextRenderer.DrawText(e.Graphics, c.Items[e.Index].ToString(), c.Font, r, Theme.Text, TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis);
        };
    }

    public void SelectTab(int tab) { ShowTab(tab); }

    void ShowTab(int tab)
    {
        pnlFiles.Visible = tab == 0; pnlAudio.Visible = tab == 1; pnlWin.Visible = tab == 2;
        tabFiles.Kind = tab == 0 ? BtnKind.Primary : BtnKind.Secondary; tabAudio.Kind = tab == 1 ? BtnKind.Primary : BtnKind.Secondary; tabWin.Kind = tab == 2 ? BtnKind.Primary : BtnKind.Secondary;
        tabFiles.Invalidate(); tabAudio.Invalidate(); tabWin.Invalidate();
        lblHot.Visible = btnFolder.Visible = tab == 0;
        if (tab == 1) RefreshAudio();
        if (tab == 2) RefreshWin();
    }

    // ---------------------------------------------------------------- aba Janelas

    sealed class WinItem { public WinInfo W; public override string ToString() { return W.ToString(); } }

    void BuildWinTab()
    {
        lblWinAllowT.Text = "ESPELHAR JANELAS DESTE COMPUTADOR"; lblWinViewT.Text = "VER UMA JANELA DE OUTRO COMPUTADOR";
        foreach (var l in new[] { lblWinAllowT, lblWinViewT }) { l.Font = Theme.F(8.5f, FontStyle.Bold); l.ForeColor = Theme.Muted; l.AutoSize = true; }
        chkAllowWin.Text = "Permitir que outros vejam janelas deste computador"; chkAllowCtl.Text = "Permitir também que controlem a janela (mouse e teclado)"; chkTop.Text = "Manter a janela espelhada por cima de tudo";
        foreach (var c in new[] { chkAllowWin, chkAllowCtl, chkTop }) { c.Font = Theme.F(10f, FontStyle.Bold); c.ForeColor = Theme.Text; c.FlatStyle = FlatStyle.Flat; c.AutoSize = false; c.Cursor = Cursors.Hand; }
        chkTop.Checked = true;
        lblWinInfo.Font = Theme.F(9f); lblWinInfo.ForeColor = Theme.Muted; lblWinInfo.AutoSize = false;
        lblWinNote.Font = Theme.F(9f); lblWinNote.ForeColor = Theme.Muted; lblWinNote.AutoSize = false;
        lblWinNote.Text = "Mostra a janela escolhida; com o controle liberado lá, quem vê pode clicar e digitar nela (a janela vem para frente no outro computador). Começa desligado; para ligar, é preciso estar neste computador. Janela minimizada não aparece.";
        cmbWin.DropDownStyle = ComboBoxStyle.DropDownList; cmbWin.FlatStyle = FlatStyle.Flat; cmbWin.BackColor = Theme.Panel2; cmbWin.ForeColor = Theme.Text; cmbWin.Font = Theme.F(10.5f);
        lstWin.BackColor = Theme.Panel; lstWin.ForeColor = Theme.Text; lstWin.BorderStyle = BorderStyle.None; lstWin.Font = Theme.F(9.5f); lstWin.IntegralHeight = false;
        pnlWin.Controls.AddRange(new Control[] { lblWinAllowT, chkAllowWin, chkAllowCtl, lblWinInfo, lblWinViewT, cmbWin, btnWinList, lstWin, btnWinOpen, chkTop, lblWinNote });

        chkAllowWin.CheckedChanged += (s, e) =>
        {
            if (syncing) return;
            if (chkAllowWin.Checked) { mirror.Allow = true; svc.Say("Espelhamento de janelas ligado nesta máquina."); }
            else { mirror.DisableAll(); svc.Say("Espelhamento de janelas desligado."); }
            RefreshWin();
        };
        chkAllowCtl.CheckedChanged += (s, e) =>
        {
            if (syncing) return;
            mirror.AllowControl = chkAllowCtl.Checked && mirror.Allow;
            svc.Say(mirror.AllowControl ? "Controle das janelas espelhadas ligado: quem vê pode clicar e digitar nelas." : "Controle das janelas espelhadas desligado.");
            RefreshWin();
        };
        btnWinList.Click += (s, e) => { var p = WinPeer(); if (p != null) { lstWin.Items.Clear(); mirror.RequestList(p.Id); } };
        btnWinOpen.Click += (s, e) => OpenSelectedWin();
        lstWin.DoubleClick += (s, e) => OpenSelectedWin();
        mirror.Listed += OnWinListed;
        mirror.Changed += OnWinChanged;
        RefreshWin();
    }

    Peer WinPeer()
    {
        var it = cmbWin.SelectedItem as PeerItem;
        if (it == null) { svc.Say("Nenhuma máquina conectada para ver."); return null; }
        return it.P;
    }

    void OnWinListed(int peerId, List<WinInfo> list)
    {
        Ui_(() =>
        {
            var p = cmbWin.SelectedItem as PeerItem;
            if (p == null || p.P.Id != peerId) return;
            lstWin.Items.Clear();
            foreach (var w in list) lstWin.Items.Add(new WinItem { W = w });
            if (list.Count == 0) svc.Say(p.P.Name + " não tem janelas para espelhar.");
        });
    }

    void OnWinChanged() { Ui_(RefreshWin); }

    void OpenSelectedWin()
    {
        var p = WinPeer(); var it = lstWin.SelectedItem as WinItem;
        if (p == null) return;
        if (it == null) { svc.Say("Escolha uma janela da lista."); return; }
        if (it.W.Minimized) { svc.Say("Essa janela está minimizada em " + p.Name + "; restaure-a lá para espelhar."); return; }
        int stream = mirror.Start(p.Id, it.W);
        if (stream < 0) return;
        var w = new MirrorWindow(mirror, p.Id, p.Name, stream, it.W.Title, chkTop.Checked);
        w.Show();
    }

    void RefreshWin()
    {
        syncing = true; chkAllowWin.Checked = mirror.Allow; chkAllowCtl.Checked = mirror.AllowControl; chkAllowCtl.Enabled = mirror.Allow; syncing = false;
        var act = mirror.ActiveOut();
        lblWinInfo.Text = (act.Length > 0 ? "Sendo espelhado agora: " + string.Join("; ", act) : (mirror.Allow ? "Ligado. Nenhuma janela sendo espelhada agora." : "Desligado.")) + (mirror.AllowControl ? "  Controle liberado." : "");
        lblWinInfo.ForeColor = act.Length > 0 ? Theme.Warn : Theme.Muted;
        bool has = cmbWin.Items.Count > 0;
        cmbWin.Enabled = btnWinList.Enabled = btnWinOpen.Enabled = has;
    }

    void LayoutWin(int p, int w)
    {
        int y = 0;
        lblWinAllowT.Location = new Point(p, y); y += Ui.S(22);
        chkAllowWin.SetBounds(p, y, w, Ui.S(28)); y += Ui.S(28);
        chkAllowCtl.SetBounds(p + Ui.S(18), y, w - Ui.S(18), Ui.S(28)); y += Ui.S(30);
        lblWinInfo.SetBounds(p, y, w, Ui.S(34)); y += Ui.S(40);
        lblWinViewT.Location = new Point(p, y); y += Ui.S(22);
        btnWinList.SetBounds(p + w - Ui.S(120), y, Ui.S(120), Ui.S(32));
        cmbWin.SetBounds(p, y, w - Ui.S(130), Ui.S(32)); y += Ui.S(40);
        lstWin.SetBounds(p, y, w, Ui.S(112)); y += Ui.S(118);
        btnWinOpen.SetBounds(p + w - Ui.S(200), y, Ui.S(200), Ui.S(36));
        chkTop.SetBounds(p, y + Ui.S(4), w - Ui.S(210), Ui.S(28)); y += Ui.S(40);
        lblWinNote.SetBounds(p, y, w, Ui.S(54));
    }

    // ---------------------------------------------------------------- aba Áudio

    static Label Cap(string t) { return new Label { Text = t, Font = Theme.F(8.5f, FontStyle.Bold), ForeColor = Theme.Muted, AutoSize = true }; }

    void BuildAudioTab()
    {
        lblSendT.Text = "ENVIAR O ÁUDIO DESTE COMPUTADOR"; lblSinkT.Text = "SAÍDA PRINCIPAL DE ÁUDIO"; lblVolT.Text = "VOLUME";
        foreach (var l in new[] { lblSendT, lblSinkT, lblVolT }) { l.Font = Theme.F(8.5f, FontStyle.Bold); l.ForeColor = Theme.Muted; l.AutoSize = true; }
        foreach (var c in new[] { chkSend, chkSink })
        { c.Font = Theme.F(10.5f, FontStyle.Bold); c.ForeColor = Theme.Text; c.FlatStyle = FlatStyle.Flat; c.AutoSize = false; c.Cursor = Cursors.Hand; }
        chkSend.Text = "Mandar o som deste computador para a saída principal";
        chkSink.Text = "Esta é a saída principal: tocar aqui o som dos outros";
        lblSendInfo.Font = Theme.F(9.5f); lblSendInfo.ForeColor = Theme.Muted; lblSendInfo.AutoSize = false;
        lblSrc.Font = Theme.F(9.5f); lblSrc.ForeColor = Theme.Accent; lblSrc.AutoSize = false;
        lblAudNote.Font = Theme.F(9f); lblAudNote.ForeColor = Theme.Muted; lblAudNote.AutoSize = false;
        lblAudNote.Text = "Tudo começa desligado ao abrir o programa. O som continua saindo também nas caixas de quem envia; para ouvir só na saída principal, abaixe o volume desses computadores. Há um atraso de cerca de 0,1 segundo.";
        cmbDev.DropDownStyle = ComboBoxStyle.DropDownList; cmbDev.FlatStyle = FlatStyle.Flat; cmbDev.BackColor = Theme.Panel2; cmbDev.ForeColor = Theme.Text; cmbDev.Font = Theme.F(10.5f);
        trkVol.Value = Math.Max(0, Math.Min(150, cfg.AudioVol));

        pnlAudio.Controls.AddRange(new Control[] { lblSendT, chkSend, lblSendInfo, lblSinkT, chkSink, cmbDev, lblVolT, trkVol, lblSrc, lblAudNote });

        foreach (var d in AudioService.OutputDevices()) cmbDev.Items.Add(new DevItem { Id = d.Key, Name = d.Value });
        int sel = cmbDev.Items.Cast<DevItem>().ToList().FindIndex(x => x.Id == cfg.AudioDevice);
        cmbDev.SelectedIndex = sel >= 0 ? sel : (cmbDev.Items.Count > 0 ? 0 : -1);

        chkSend.CheckedChanged += (s, e) =>
        {
            if (syncing) return;
            if (chkSend.Checked) { string err; if (!audio.StartSend(out err)) { svc.Say("Não foi possível enviar o áudio: " + err); RefreshAudio(); } }
            else audio.StopSend();
        };
        chkSink.CheckedChanged += (s, e) =>
        {
            if (syncing) return;
            if (chkSink.Checked) { string err; if (!audio.StartSink(SelDev(), trkVol.Value / 100f, out err)) { svc.Say("Não foi possível tocar o áudio: " + err); RefreshAudio(); } }
            else audio.StopSink();
        };
        cmbDev.SelectionChangeCommitted += (s, e) =>
        {
            cfg.AudioDevice = SelDev(); cfg.Save();
            if (audio.SinkRunning) { audio.StopSink(false); string err; if (!audio.StartSink(SelDev(), trkVol.Value / 100f, out err)) svc.Say("Não foi possível trocar a saída: " + err); }
        };
        trkVol.Scroll += (s, e) => { audio.SetGain(trkVol.Value / 100f); cfg.AudioVol = trkVol.Value; cfg.Save(); lblVolT.Text = "VOLUME  ·  " + trkVol.Value + "%"; };
        lblVolT.Text = "VOLUME  ·  " + trkVol.Value + "%";
        audio.Changed += OnAudioChanged;
        RefreshAudio();
    }

    sealed class DevItem { public string Id, Name; public override string ToString() { return Name; } }
    string SelDev() { var d = cmbDev.SelectedItem as DevItem; return d == null ? "" : d.Id; }

    void OnAudioChanged() { Ui_(RefreshAudio); }

    void RefreshAudio()
    {
        syncing = true;
        chkSend.Checked = audio.Sending; chkSink.Checked = audio.SinkRunning;
        syncing = false;
        cmbDev.Enabled = cmbDev.Items.Count > 0;
        string info;
        if (audio.SinkRunning) info = "Este computador é a saída principal, então não precisa enviar o próprio som.";
        else if (audio.SinkId >= 0) info = "Saída principal: " + audio.SinkName + (audio.Sending ? "." : ". Ligue a opção acima para mandar o som para lá.");
        else info = "Ainda não há uma saída principal. Ligue a opção abaixo no computador que vai tocar o som.";
        lblSendInfo.Text = info;
        var src = audio.ActiveSources();
        lblSrc.Text = audio.SinkRunning ? (src.Length > 0 ? "Recebendo agora de: " + string.Join(", ", src) : "Nenhum computador está enviando som agora.") : "";
    }

    void LayoutAudio(int p, int w)
    {
        int y = 0;
        lblSendT.Location = new Point(p, y); y += Ui.S(22);
        chkSend.SetBounds(p, y, w, Ui.S(28)); y += Ui.S(32);
        lblSendInfo.SetBounds(p, y, w, Ui.S(40)); y += Ui.S(52);
        lblSinkT.Location = new Point(p, y); y += Ui.S(22);
        chkSink.SetBounds(p, y, w, Ui.S(28)); y += Ui.S(34);
        cmbDev.SetBounds(p, y, w, Ui.S(32)); y += Ui.S(42);
        lblVolT.Location = new Point(p, y); y += Ui.S(20);
        trkVol.SetBounds(p - Ui.S(4), y, w + Ui.S(8), Ui.S(32)); y += Ui.S(38);
        lblSrc.SetBounds(p, y, w, Ui.S(24)); y += Ui.S(28);
        lblAudNote.SetBounds(p, y, w, Ui.S(56));
    }

    protected override void OnLayout(LayoutEventArgs e) { base.OnLayout(e); Layout_(); }

    void Layout_()
    {
        int p = Ui.S(24), w = ClientSize.Width - 2 * p, y = Ui.S(20);
        lblTitle.SetBounds(p, y, w, Ui.S(34));
        tabFiles.SetBounds(p, Ui.S(64), Ui.S(170), Ui.S(36));
        tabAudio.SetBounds(p + Ui.S(178), Ui.S(64), Ui.S(100), Ui.S(36));
        tabWin.SetBounds(p + Ui.S(286), Ui.S(64), Ui.S(110), Ui.S(36));
        int top = Ui.S(112), panelH = Ui.S(372);
        pnlFiles.SetBounds(0, top, ClientSize.Width, panelH);
        pnlAudio.SetBounds(0, top, ClientSize.Width, panelH);
        pnlWin.SetBounds(0, top, ClientSize.Width, panelH);
        LayoutAudio(p, w); LayoutWin(p, w);
        y = 0;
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
        int logTop = top + panelH + Ui.S(8);
        log.SetBounds(p, logTop, w, Math.Max(Ui.S(60), bottom - Ui.S(30) - Ui.S(10) - hotH - Ui.S(8) - logTop));
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { timer.Stop(); timer.Dispose(); svc.Info -= onInfo; svc.Progress -= onProg; audio.Changed -= OnAudioChanged; mirror.Listed -= OnWinListed; mirror.Changed -= OnWinChanged; }
        base.Dispose(disposing);
    }
}
