using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace MouseHub;

sealed class JoinView : Control
{
    readonly MainForm main;
    readonly Config cfg;
    ClientLink link;
    ShareService svc;
    AudioService audio;
    MirrorService mirror;
    volatile List<Peer> peers = new List<Peer>();
    bool connected, busy, advanced, active;

    readonly Card cForm = new Card(), cMe = new Card(), cMap = new Card();
    readonly Label lblTitle = new Label(), lblSub = new Label(), lblErr = new Label();
    readonly Label lblCodeT = Small("CÓDIGO DA SESSÃO"), lblNameT = Small("NOME DESTA MÁQUINA"), lblIpT = Small("ENDEREÇO DO HOST (OPCIONAL)");
    readonly Field fCode = new Field(), fName = new Field(), fIp = new Field();
    readonly UiButton btnConnect = new UiButton { Text = "Conectar", Kind = BtnKind.Primary };
    readonly UiButton btnBack = new UiButton { Text = "Voltar" };
    readonly UiButton btnDiag = new UiButton { Text = "Diagnóstico de rede", Kind = BtnKind.Ghost, Font = Theme.F(9f) };
    readonly UiButton btnAdv = new UiButton { Text = "Avançado: informar o endereço do host", Kind = BtnKind.Ghost, Font = Theme.F(9f) };

    readonly Label lblMeT = Small("ESTA MÁQUINA"), lblMe = new Label(), lblPos = new Label(), lblHost = new Label(), lblMapT = Small("MAPA DA MESA");
    readonly Pill pillActive = new Pill();
    readonly MapView map = new MapView { Editable = false };
    readonly UiButton btnDisc = new UiButton { Text = "Desconectar", Kind = BtnKind.Danger };
    readonly UiButton btnShare = new UiButton { Text = "Compartilhar texto, arquivos e áudio", Kind = BtnKind.Secondary };
    readonly Label lblNote = new Label();

    static Label Small(string t) { return new Label { Text = t, Font = Theme.F(8.5f, FontStyle.Bold), ForeColor = Theme.Muted, BackColor = Theme.Panel, AutoSize = true }; }

    public JoinView(MainForm m)
    {
        main = m; cfg = m.Cfg; BackColor = Theme.Bg;

        lblTitle.Text = "Entrar em uma sessão"; lblTitle.Font = Theme.F(17f, FontStyle.Bold); lblTitle.ForeColor = Theme.Text; lblTitle.BackColor = Theme.Panel; lblTitle.AutoSize = false;
        lblSub.Text = "Digite o código que aparece no computador que tem o mouse e o teclado."; lblSub.Font = Theme.F(10f); lblSub.ForeColor = Theme.Muted; lblSub.BackColor = Theme.Panel; lblSub.AutoSize = false;
        lblErr.Font = Theme.F(9.5f); lblErr.ForeColor = Theme.Muted; lblErr.BackColor = Theme.Panel; lblErr.AutoSize = false;
        fCode.Box.CharacterCasing = CharacterCasing.Upper; fCode.Box.MaxLength = 6; fCode.Font = Theme.Mono(16f);
        fName.Box.Text = cfg.MachineName; fName.Box.MaxLength = 24;
        fIp.Box.Text = "";
        lblIpT.Visible = fIp.Visible = false;
        cForm.Controls.AddRange(new Control[] { lblTitle, lblSub, lblCodeT, fCode, lblNameT, fName, lblIpT, fIp, btnAdv, lblErr, btnDiag, btnBack, btnConnect });

        lblMe.Font = Theme.F(22f, FontStyle.Bold); lblMe.ForeColor = Theme.Text; lblMe.BackColor = Theme.Panel; lblMe.AutoSize = false;
        lblPos.Font = Theme.F(10.5f); lblPos.ForeColor = Theme.Muted; lblPos.BackColor = Theme.Panel; lblPos.AutoSize = false;
        lblHost.Font = Theme.F(9.5f); lblHost.ForeColor = Theme.Muted; lblHost.BackColor = Theme.Panel; lblHost.AutoSize = false;
        pillActive.BackColor = Theme.Panel; pillActive.Set("Em espera", Theme.Muted);
        map.BackColor = Theme.Panel;
        lblNote.Font = Theme.F(9f); lblNote.ForeColor = Theme.Accent; lblNote.BackColor = Theme.Panel; lblNote.AutoSize = false;
        btnShare.Click += (s, e) => { if (svc != null) main.ShowShare(svc, audio, mirror, null); };
        cMe.Controls.AddRange(new Control[] { lblMeT, lblMe, pillActive, lblPos, lblNote, lblHost, btnShare, btnDisc });
        cMap.Controls.AddRange(new Control[] { lblMapT, map });
        cMe.Visible = cMap.Visible = false;
        Controls.AddRange(new Control[] { cForm, cMe, cMap });

        btnDiag.Click += (s, e) => { var d = new DiagForm(fCode.Box.Text.Trim(), fIp.Box.Text.Trim(), cfg.LastHost); d.Show(FindForm()); };
        btnBack.Click += (s, e) => { Stop(); main.ShowHome(); };
        btnConnect.Click += (s, e) => { if (busy) CancelConnect(); else Connect(fCode.Box.Text.Trim(), fIp.Box.Text.Trim()); };
        btnDisc.Click += (s, e) => { Stop(); ShowForm(); };
        btnAdv.Click += (s, e) => { advanced = !advanced; lblIpT.Visible = fIp.Visible = advanced; PerformLayout(); };
        fCode.Box.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter && !busy) { Connect(fCode.Box.Text.Trim(), fIp.Box.Text.Trim()); e.SuppressKeyPress = true; } };
        Shown_();
    }

    void Shown_() { HandleCreated += (s, e) => fCode.Box.Focus(); }

    public void SetName(string n) { fName.Box.Text = n; }

    public void AutoConnect(string code, string ip)
    {
        fCode.Box.Text = code;
        if (!string.IsNullOrEmpty(ip)) { advanced = true; fIp.Box.Text = ip; lblIpT.Visible = fIp.Visible = true; PerformLayout(); }
        Connect(code, ip);
    }

    // ---------------------------------------------------------------- conexão

    void Ui_(Action a)
    {
        if (IsDisposed || !IsHandleCreated) return;
        try { BeginInvoke(a); } catch { }
    }

    void Connect(string code, string ip)
    {
        if (string.IsNullOrEmpty(ip) && code.Length != 6) { Err("Digite o código de 6 letras da sessão.", true); return; }
        var name = fName.Box.Text.Trim(); if (name.Length == 0) name = Environment.MachineName;
        cfg.MachineName = name; cfg.Save();
        Err("", false);
        busy = true; btnConnect.Text = "Cancelar"; btnConnect.Kind = BtnKind.Secondary; btnConnect.Invalidate();
        link = new ClientLink { HintIp = cfg.LastHost };
        link.StateChanged += (st, msg) => Ui_(() => OnState(st, msg));
        link.LayoutReceived += t => Ui_(() => OnLayout_(t));
        link.ActiveChanged += a => Ui_(() => OnActive(a));
        var lk = link;
        peers = new List<Peer>();
        var sh = svc = new ShareService
        {
            Enabled = cfg.Share,
            GetPeers = () => peers,
            Transmit = (d, t, b) => lk.SendShare(d, t, b),
            GetClipboard = main.GetClip, SetClipboard = main.SetClip, AskAccept = main.AskFile
        };
        var au = audio = new AudioService
        {
            MyId = () => lk.Id,
            NameOf = id => { var pr = peers.FirstOrDefault(x => x.Id == id); return pr != null ? pr.Name : "máquina " + id; },
            ToSink = b => lk.SendShare(FrameType.AudioDst, FrameType.Audio, b),
            Ctl = s2 => lk.SendShare(0, FrameType.AudioCtl, System.Text.Encoding.UTF8.GetBytes(s2))
        };
        au.Info += sh.Say;
        DevShare.Attach(sh, au);
        var mi = mirror = new MirrorService { Transmit = (d, t, b) => lk.SendShare(d, t, b), NameOf = au.NameOf };
        mi.Info += sh.Say; mi.Attention += main.Balloon;
        DevShare.AttachMirror(mi);
        lk.ShareFrame += (t, src, rest) => { sh.Handle(t, src, rest); au.Handle(t, src, rest); mi.Handle(t, src, rest); };
        lk.SessionEnded += () => { sh.ResetAll(); au.SessionLost(); mi.ResetAll(); };
        sh.Info += t => Ui_(() => lblNote.Text = t);
        sh.Attention += main.Balloon;
        link.Start(code, name, ip);
    }

    void CancelConnect() { Stop(); ShowForm(); }

    void Stop()
    {
        main.CloseShare();
        if (svc != null) { svc.Dispose(); svc = null; }
        if (audio != null) { audio.Dispose(); audio = null; }
        if (mirror != null) { mirror.Dispose(); mirror = null; }
        if (link != null) { link.Stop(); link = null; }
        main.SessionActive = false; connected = false; busy = false; active = false;
    }

    void Err(string msg, bool bad) { lblErr.Text = msg; lblErr.ForeColor = bad ? Theme.Danger : Theme.Muted; }

    void ShowForm()
    {
        connected = false; busy = false;
        cForm.Visible = true; cMe.Visible = cMap.Visible = false;
        btnConnect.Text = "Conectar"; btnConnect.Kind = BtnKind.Primary; btnConnect.Invalidate();
        main.SetStatus("Pronto", Theme.Muted); main.SessionActive = false;
        PerformLayout();
    }

    void OnState(LinkState st, string msg)
    {
        if (link == null) return;
        switch (st)
        {
            case LinkState.Searching:
            case LinkState.Connecting:
                if (!connected) Err(msg, false); else main.SetStatus("Reconectando…", Theme.Warn);
                if (connected) pillActive.Set("Reconectando…", Theme.Warn);
                break;
            case LinkState.Reconnecting:
                if (!connected) Err(msg, false);
                main.SetStatus("Reconectando…", Theme.Warn);
                if (connected) pillActive.Set("Reconectando…", Theme.Warn);
                break;
            case LinkState.Connected:
                connected = true; busy = false; main.SessionActive = true;
                if (link.HostIp.Length > 0 && cfg.LastHost != link.HostIp) { cfg.LastHost = link.HostIp; cfg.Save(); }
                main.SetStatus("Conectado", Theme.Ok);
                lblMe.Text = link.MyName;
                lblHost.Text = "Conectada a " + link.HostName + " (número " + link.Id + ").";
                lblPos.Text = "Aguardando o mapa da sessão…";
                pillActive.Set(active ? "Sendo controlada agora" : "Em espera", active ? Theme.Ok : Theme.Muted);
                cForm.Visible = false; cMe.Visible = cMap.Visible = true;
                PerformLayout();
                break;
            case LinkState.Failed:
                Stop(); ShowForm(); Err(msg, true);
                break;
        }
    }

    void OnActive(bool a)
    {
        active = a;
        if (!connected) return;
        pillActive.Set(a ? "Sendo controlada agora" : "Em espera", a ? Theme.Ok : Theme.Muted);
        foreach (var n in map.Nodes) n.Active = n.Self && a;
        map.Invalidate();
    }

    void OnLayout_(string text)
    {
        string profile = "", host = "", self = "";
        var nodes = new List<MapNode>();
        var plist = new List<Peer>();
        foreach (var line in text.Split('\n'))
        {
            int eq = line.IndexOf('='); if (eq < 0) continue;
            string k = line.Substring(0, eq), v = line.Substring(eq + 1).Trim();
            if (k == "profile") profile = v; else if (k == "host") host = v; else if (k == "self") self = v;
            else if (k == "peer")
            {
                var pp = v.Split(new[] { '|' }, 2); int pid;
                if (pp.Length == 2 && int.TryParse(pp[0], out pid) && link != null && pid != link.Id) plist.Add(new Peer { Id = pid, Name = pp[1] });
            }
            else if (k == "node")
            {
                var p = v.Split('|'); int x, y;
                if (p.Length == 4 && int.TryParse(p[1], out x) && int.TryParse(p[2], out y)) nodes.Add(new MapNode { Name = p[0], X = x, Y = y, Online = p[3] == "1" });
            }
        }
        foreach (var n in nodes) { n.Self = string.Equals(n.Name, self, StringComparison.OrdinalIgnoreCase); n.Active = n.Self && active; if (n.Self) n.Online = true; }
        nodes.Insert(0, new MapNode { Name = host, IsHost = true, Online = true });
        plist.Insert(0, new Peer { Id = 0, Name = host.Length > 0 ? host : "principal" });
        peers = plist;
        map.Nodes = nodes; map.Invalidate();
        lblMe.Text = self.Length > 0 ? self : lblMe.Text;
        lblMapT.Text = "MAPA DA MESA  ·  " + profile.ToUpperInvariant();

        var me = nodes.FirstOrDefault(n => n.Self);
        if (me == null) { lblPos.Text = "Esta máquina ainda não foi posicionada no mapa. No computador principal, arraste-a para o lugar certo."; return; }
        var lines = new List<string>();
        Action<int, int, string> side = (dx, dy, word) =>
        {
            var o = nodes.FirstOrDefault(n => n.Placed && n.X == me.X + dx && n.Y == me.Y + dy);
            if (o != null) lines.Add(o.Name + " fica " + word);
        };
        side(0, -1, "acima de você"); side(0, 1, "abaixo de você"); side(-1, 0, "à sua esquerda"); side(1, 0, "à sua direita");
        lblPos.Text = lines.Count == 0 ? "Posição no mapa: sem vizinhas diretas." : "Posição no mapa:\n" + string.Join("\n", lines);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) Stop();
        base.Dispose(disposing);
    }

    // ---------------------------------------------------------------- layout da tela

    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        int p = Ui.S(32);
        if (cForm.Visible)
        {
            int w = Ui.S(540), h = Ui.S(500) + (advanced ? Ui.S(84) : 0);
            cForm.SetBounds((Width - w) / 2, Math.Max(Ui.S(16), (Height - h) / 2), w, h);
            int iw = w - 2 * p, y = Ui.S(30);
            lblTitle.SetBounds(p, y, iw, Ui.S(36)); y += Ui.S(40);
            lblSub.SetBounds(p, y, iw, Ui.S(26)); y += Ui.S(46);
            lblCodeT.Location = new Point(p, y); y += Ui.S(22);
            fCode.SetBounds(p, y, iw, Ui.S(52)); y += Ui.S(52) + Ui.S(18);
            lblNameT.Location = new Point(p, y); y += Ui.S(22);
            fName.SetBounds(p, y, iw, Ui.S(44)); y += Ui.S(44) + Ui.S(10);
            if (advanced)
            {
                y += Ui.S(6); lblIpT.Location = new Point(p, y); y += Ui.S(22);
                fIp.SetBounds(p, y, iw, Ui.S(44)); y += Ui.S(44) + Ui.S(10);
            }
            btnAdv.SetBounds(p - Ui.S(8), y, Ui.S(320), Ui.S(30)); y += Ui.S(32);
            lblErr.SetBounds(p, y, iw, Ui.S(86));
            btnConnect.SetBounds(w - p - Ui.S(160), h - p - Ui.S(46), Ui.S(160), Ui.S(46));
            btnDiag.SetBounds(p - Ui.S(8), h - p - Ui.S(38), Ui.S(170), Ui.S(30));
            btnBack.SetBounds(w - p - Ui.S(160) - Ui.S(12) - Ui.S(110), h - p - Ui.S(46), Ui.S(110), Ui.S(46));
        }
        else
        {
            int m = Ui.S(24), g = Ui.S(16), lw = Ui.S(360);
            cMe.SetBounds(m, m, lw, Height - 2 * m);
            cMap.SetBounds(m + lw + g, m, Math.Max(Ui.S(300), Width - 2 * m - lw - g), Height - 2 * m);
            int q = Ui.S(24);
            lblMeT.Location = new Point(q, Ui.S(22));
            lblMe.SetBounds(q, Ui.S(44), lw - 2 * q, Ui.S(44));
            pillActive.Location = new Point(q, Ui.S(98));
            lblPos.SetBounds(q, Ui.S(150), lw - 2 * q, Ui.S(130));
            btnDisc.SetBounds(q, cMe.Height - q - Ui.S(46), lw - 2 * q, Ui.S(46));
            btnShare.SetBounds(q, btnDisc.Top - Ui.S(12) - Ui.S(46), lw - 2 * q, Ui.S(46));
            lblHost.SetBounds(q, btnShare.Top - Ui.S(48), lw - 2 * q, Ui.S(40));
            lblNote.SetBounds(q, Ui.S(284), lw - 2 * q, Math.Max(Ui.S(20), lblHost.Top - Ui.S(284) - Ui.S(6)));
            lblMapT.Location = new Point(Ui.S(22), Ui.S(24));
            map.SetBounds(Ui.S(14), Ui.S(54), cMap.Width - Ui.S(28), cMap.Height - Ui.S(54) - Ui.S(16));
        }
    }
}
