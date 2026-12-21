using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Net;
using System.Text;
using System.Windows.Forms;

namespace MouseHub;

sealed class HostView : Control
{
    readonly MainForm main;
    readonly Config cfg;
    HostServer server;
    HostController ctl;
    ShareService svc;
    AudioService audio;
    MirrorService mirror;

    readonly Card cSession = new Card(), cMachines = new Card(), cMap = new Card();
    readonly Label lblCodeTitle = Small("CÓDIGO DA SESSÃO"), lblCode = new Label(), lblAddr = new Label(), lblHelp = new Label();
    readonly Label lblMachTitle = Small("MÁQUINAS"), lblMapTitle = Small("MAPA DA MESA"), lblProfile = new Label(), lblHint = new Label(), lblFoot = new Label();
    readonly UiButton btnCopy = new UiButton { Text = "Copiar", Kind = BtnKind.Secondary };
    readonly UiButton btnPrev = new UiButton { Text = "‹" }, btnNext = new UiButton { Text = "›" };
    readonly UiButton btnNew = new UiButton { Text = "Novo" }, btnDel = new UiButton { Text = "Excluir" };
    readonly UiButton btnStop = new UiButton { Text = "Encerrar sessão", Kind = BtnKind.Danger };
    readonly UiButton btnFw = new UiButton { Text = "Liberar firewall", Kind = BtnKind.Secondary };
    readonly UiButton btnShare = new UiButton { Text = "Compartilhar", Kind = BtnKind.Secondary };
    readonly MachineList list = new MachineList();
    readonly MapView map = new MapView { Editable = true };
    readonly System.Windows.Forms.Timer footTimer = new System.Windows.Forms.Timer { Interval = 4000 };
    const string DefaultFoot = "Ctrl+Alt+F1…F9: ir à máquina  ·  ScrollLock: voltar  ·  Ctrl+Alt+L: layout  ·  Ctrl+Alt+V / B: texto";
    const string ShareHint = "No principal: Ctrl+Alt+V envia o texto copiado para a máquina que você está controlando; Ctrl+Alt+B traz de lá o texto copiado.";

    static Label Small(string t)
    {
        return new Label { Text = t, Font = Theme.F(8.5f, FontStyle.Bold), ForeColor = Theme.Muted, BackColor = Theme.Panel, AutoSize = true };
    }

    Profile P { get { return cfg.Cur; } }

    public HostView(MainForm m)
    {
        main = m; cfg = m.Cfg; BackColor = Theme.Bg;

        lblCode.Font = Theme.Mono(30f); lblCode.ForeColor = Theme.AccentHi; lblCode.BackColor = Theme.Panel; lblCode.AutoSize = true;
        lblAddr.Font = Theme.F(9.5f); lblAddr.ForeColor = Theme.Muted; lblAddr.BackColor = Theme.Panel; lblAddr.AutoSize = false;
        lblHelp.Font = Theme.F(9.5f); lblHelp.ForeColor = Theme.Muted; lblHelp.BackColor = Theme.Panel; lblHelp.AutoSize = false;
        lblHelp.Text = "Nos outros computadores, abra o Mouse Hub → “Entrar em uma sessão” e digite o código.";
        lblProfile.Font = Theme.F(10.5f, FontStyle.Bold); lblProfile.ForeColor = Theme.Text; lblProfile.BackColor = Theme.Panel;
        lblProfile.TextAlign = ContentAlignment.MiddleCenter; lblProfile.AutoSize = false;
        lblHint.Font = Theme.F(9f); lblHint.ForeColor = Theme.Muted; lblHint.BackColor = Theme.Panel; lblHint.AutoSize = false;
        lblHint.Text = "Arraste as máquinas para onde elas estão na sua mesa. Ao levar o cursor até a borda de uma tela, o controle passa para a vizinha.";
        lblFoot.Font = Theme.F(9f); lblFoot.ForeColor = Theme.Muted; lblFoot.BackColor = Theme.Bg; lblFoot.AutoSize = false; lblFoot.Text = DefaultFoot;
        lblFoot.TextAlign = ContentAlignment.MiddleLeft;
        list.BackColor = Theme.Panel;
        map.BackColor = Theme.Panel;

        cSession.Controls.AddRange(new Control[] { lblCodeTitle, lblCode, btnCopy, lblAddr, lblHelp });
        cMachines.Controls.AddRange(new Control[] { lblMachTitle, list });
        cMap.Controls.AddRange(new Control[] { lblMapTitle, btnPrev, lblProfile, btnNext, btnNew, btnDel, map, lblHint });
        Controls.AddRange(new Control[] { cSession, cMachines, cMap, lblFoot, btnShare, btnFw, btnStop });

        btnCopy.Click += (s, e) => CopyCode();
        btnStop.Click += (s, e) => { Shutdown(); main.ShowHome(); };
        btnFw.Click += (s, e) => OpenFirewall();
        btnShare.Click += (s, e) => { if (svc != null) main.ShowShare(svc, audio, mirror, ShareHint); };
        btnPrev.Click += (s, e) => SwitchProfile(-1);
        btnNext.Click += (s, e) => SwitchProfile(1);
        btnNew.Click += (s, e) => NewProfile();
        btnDel.Click += (s, e) => DeleteProfile();
        map.Edited += OnMapEdited;
        footTimer.Tick += (s, e) => { footTimer.Stop(); lblFoot.Text = DefaultFoot; };

        try { StartServer(); }
        catch (Exception ex)
        {
            lblCode.Text = "—";
            lblHelp.Text = "Não foi possível iniciar a sessão: " + ex.Message;
            lblHelp.ForeColor = Theme.Danger;
            main.SetStatus("Erro", Theme.Danger);
        }
        RefreshAll();
    }

    void StartServer()
    {
        server = new HostServer { HostName = Environment.MachineName };
        server.Start();
        ctl = new HostController(server);
        ctl.Notice += s => Ui_(() => Foot(s));
        ctl.ActiveChanged += () => Ui_(RefreshUi);
        ctl.CycleProfile += () => Ui_(() => { SwitchProfile(1); Foot("Layout: " + P.Name); });
        server.RosterChanged += () => Ui_(RefreshAll);
        server.Notice += m => Ui_(() => Foot(m));
        server.Joined += c => Ui_(() => AutoPlace(c));
        var srv = server;
        var sh = svc = new ShareService
        {
            Enabled = cfg.Share,
            GetPeers = () => srv.Snapshot().Select(c => new Peer { Id = c.Id, Name = c.Name }).ToList(),
            Transmit = (d, t, b) => srv.SendShare(d, t, b),
            Throttle = d => srv.Throttle(d, 6),
            GetClipboard = main.GetClip, SetClipboard = main.SetClip, AskAccept = main.AskFile
        };
        var au = audio = new AudioService
        {
            MyId = () => 0,
            NameOf = id => id == 0 ? srv.HostName : (srv.Get(id) != null ? srv.Get(id).Name : "máquina " + id),
            ToSink = b => srv.SinkId > 0 && srv.SendShare(srv.SinkId, FrameType.Audio, b),
            Ctl = s2 => { if (s2 == "sink|on") srv.SetSink(0); else if (s2 == "sink|off" && srv.SinkId == 0) srv.SetSink(-1); return true; }
        };
        au.Info += sh.Say;
        srv.SinkChanged += (id, name) => au.SetSinkInfo(id, name);
        DevShare.Attach(sh, au);
        var mi = mirror = new MirrorService { Transmit = (d, t, b) => srv.SendShare(d, t, b), NameOf = au.NameOf };
        mi.Info += sh.Say; mi.Attention += main.Balloon;
        srv.Left += c => mi.PeerGone(c.Id);
        DevShare.AttachMirror(mi);
        srv.ShareFrame += (t, src, rest) => { sh.Handle(t, src, rest); au.Handle(t, src, rest); mi.Handle(t, src, rest); };
        srv.Left += c => sh.PeerGone(c.Id);
        sh.Info += t => Ui_(() => Foot(t));
        sh.Attention += main.Balloon;
        ctl.ShareHotkey += push => Ui_(() => OnShareHotkey(push));
        ctl.SetLayout(P.Cells);
        ctl.Start();
        main.SessionActive = true;
        lblCode.Text = server.Code;
        var ips = NetUtil.LocalAddresses().Select(a => a.ToString()).ToArray();
        lblAddr.Text = (ips.Length > 0 ? "Endereço deste computador: " + string.Join(", ", ips) : "Sem rede detectada") + "  ·  porta " + server.Port;
    }

    void Ui_(Action a)
    {
        if (IsDisposed || !IsHandleCreated) return;
        try { BeginInvoke(a); } catch { }
    }

    void OnShareHotkey(bool push)
    {
        int dst = ctl == null ? 0 : ctl.CurrentId;
        if (svc == null) return;
        if (!svc.Enabled) { Foot("Compartilhamento desligado. Clique em “Compartilhar” para ligar."); return; }
        if (dst == 0) { Foot("Controle uma máquina primeiro (Ctrl+Alt+F1…) para enviar ou trazer texto."); return; }
        if (push) svc.SendText(dst, main.GetClip()); else svc.RequestText(dst);
    }

    void Foot(string s) { lblFoot.Text = s; footTimer.Stop(); footTimer.Start(); }

    void Shutdown()
    {
        footTimer.Stop();
        main.CloseShare();
        if (svc != null) { svc.Dispose(); svc = null; }
        if (audio != null) { audio.Dispose(); audio = null; }
        if (mirror != null) { mirror.Dispose(); mirror = null; }
        if (ctl != null) { ctl.Stop(); ctl = null; }
        if (server != null) { server.Stop(); server = null; }
        main.SessionActive = false;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { Shutdown(); footTimer.Dispose(); }
        base.Dispose(disposing);
    }

    // ---------------------------------------------------------------- dados

    void AutoPlace(ClientConn c)
    {
        if (!P.Cells.ContainsKey(c.Name))
        {
            var spot = FreeSpot();
            if (spot.HasValue) { P.Cells[c.Name] = spot.Value; cfg.Save(); }
        }
        RefreshAll();
    }

    Point? FreeSpot()
    {
        var order = new List<Point> { new Point(0, 1), new Point(1, 0), new Point(-1, 0), new Point(0, -1), new Point(1, 1), new Point(-1, 1), new Point(1, -1), new Point(-1, -1) };
        order.RemoveAll(p => p.X < MapView.MinX || p.X > MapView.MaxX || p.Y < MapView.MinY || p.Y > MapView.MaxY);
        for (int y = MapView.MinY; y <= MapView.MaxY; y++) for (int x = MapView.MinX; x <= MapView.MaxX; x++) order.Add(new Point(x, y));
        foreach (var p in order)
            if (!(p.X == 0 && p.Y == 0) && !P.Cells.Values.Contains(p)) return p;
        return null;
    }

    void OnMapEdited(MapNode n)
    {
        if (n.Placed) P.Cells[n.Name] = new Point(n.X, n.Y); else P.Cells.Remove(n.Name);
        cfg.Save();
        RefreshAll();
    }

    void SwitchProfile(int d)
    {
        int n = cfg.Profiles.Count; if (n < 2) return;
        cfg.Current = (cfg.Current + d + n) % n; cfg.Save();
        RefreshAll();
    }

    void NewProfile()
    {
        var name = PromptForm.Ask(FindForm(), "Novo layout", "Nome do layout (cópia do atual):", "Layout " + (cfg.Profiles.Count + 1));
        if (string.IsNullOrWhiteSpace(name)) return;
        cfg.Profiles.Add(P.Clone(name)); cfg.Current = cfg.Profiles.Count - 1; cfg.Save();
        RefreshAll();
    }

    void DeleteProfile()
    {
        if (cfg.Profiles.Count < 2) return;
        if (MessageBox.Show(FindForm(), "Excluir o layout “" + P.Name + "”?", "Mouse Hub", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        cfg.Profiles.RemoveAt(cfg.Current); cfg.Current = 0; cfg.Save();
        RefreshAll();
    }

    string LayoutText(string self)
    {
        var roster = server.Snapshot().Select(c => c.Name).ToList();
        var sb = new StringBuilder();
        sb.Append("profile=").Append(P.Name).Append('\n');
        sb.Append("host=").Append(server.HostName).Append('\n');
        sb.Append("self=").Append(self).Append('\n');
        foreach (var c in server.Snapshot()) sb.Append("peer=").Append(c.Id).Append('|').Append(c.Name).Append('\n');
        foreach (var kv in P.Cells)
            sb.Append("node=").Append(kv.Key).Append('|').Append(kv.Value.X).Append('|').Append(kv.Value.Y).Append('|')
              .Append(roster.Contains(kv.Key, StringComparer.OrdinalIgnoreCase) ? 1 : 0).Append('\n');
        return sb.ToString();
    }

    void RefreshAll()
    {
        if (server == null) { RefreshUi(); return; }
        if (ctl != null) ctl.SetLayout(P.Cells);
        foreach (var c in server.Snapshot()) c.Send(Wire.BuildText(FrameType.Layout, LayoutText(c.Name)));
        RefreshUi();
    }

    void RefreshUi()
    {
        var roster = server == null ? new ClientConn[0] : server.Snapshot().OrderBy(c => c.Id).ToArray();
        int active = ctl == null ? 0 : ctl.CurrentId;

        list.Rows = roster.Select(c => new MachineRow { Id = c.Id, Name = c.Name, Sub = (c.W > 0 ? c.W + "×" + c.H + "  ·  " : "") + c.Address, Active = c.Id == active }).ToList();
        list.Empty = "Nenhuma máquina conectada ainda.\n\nNos outros computadores, abra o Mouse Hub e escolha “Entrar em uma sessão”.";
        list.Invalidate();
        lblMachTitle.Text = "MÁQUINAS  ·  " + roster.Length;

        var nodes = new List<MapNode> { new MapNode { Name = server != null ? server.HostName : Environment.MachineName, IsHost = true, Online = true, Active = active == 0 && roster.Length > 0 && false } };
        foreach (var kv in P.Cells)
        {
            var c = roster.FirstOrDefault(r => string.Equals(r.Name, kv.Key, StringComparison.OrdinalIgnoreCase));
            nodes.Add(new MapNode { Name = kv.Key, X = kv.Value.X, Y = kv.Value.Y, Online = c != null, Active = c != null && c.Id == active });
        }
        foreach (var c in roster)
            if (!P.Cells.ContainsKey(c.Name)) nodes.Add(new MapNode { Name = c.Name, Placed = false, Online = true, Active = c.Id == active });
        map.Nodes = nodes; map.Invalidate();

        lblProfile.Text = P.Name + (cfg.Profiles.Count > 1 ? "   (" + (cfg.Current + 1) + "/" + cfg.Profiles.Count + ")" : "");
        btnDel.Enabled = btnPrev.Enabled = btnNext.Enabled = cfg.Profiles.Count > 1;

        if (server != null)
        {
            if (roster.Length == 0) main.SetStatus("Aguardando máquinas", Theme.Warn);
            else main.SetStatus(roster.Length + (roster.Length == 1 ? " máquina conectada" : " máquinas conectadas"), Theme.Ok);
        }
    }

    // ---------------------------------------------------------------- ações

    void CopyCode()
    {
        try { Clipboard.SetText(lblCode.Text); } catch { }
        btnCopy.Text = "Copiado ✓";
        var t = new System.Windows.Forms.Timer { Interval = 1500 };
        t.Tick += (s, e) => { t.Stop(); t.Dispose(); btnCopy.Text = "Copiar"; };
        t.Start();
    }

    void OpenFirewall()
    {
        try
        {
            var exe = Application.ExecutablePath;
            Process.Start(new ProcessStartInfo("netsh", "advfirewall firewall add rule name=\"MouseHub\" dir=in action=allow program=\"" + exe + "\" enable=yes profile=any")
            { Verb = "runas", UseShellExecute = true, WindowStyle = ProcessWindowStyle.Hidden });
            Foot("Regra de firewall solicitada. Se aceitou o pedido do Windows, está pronto.");
        }
        catch { Foot("Liberação do firewall cancelada."); }
    }

    // ---------------------------------------------------------------- layout da tela

    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        int m = Ui.S(24), g = Ui.S(16), leftW = Ui.S(340), barH = Ui.S(42), gapBar = Ui.S(14);
        int bodyH = Height - 2 * m - barH - gapBar;
        int sessH = Ui.S(214);
        cSession.SetBounds(m, m, leftW, sessH);
        cMachines.SetBounds(m, m + sessH + g, leftW, Math.Max(Ui.S(120), bodyH - sessH - g));
        cMap.SetBounds(m + leftW + g, m, Math.Max(Ui.S(300), Width - 2 * m - leftW - g), bodyH);

        int by = Height - m - barH;
        btnStop.SetBounds(Width - m - Ui.S(160), by, Ui.S(160), barH);
        btnFw.SetBounds(btnStop.Left - Ui.S(10) - Ui.S(150), by, Ui.S(150), barH);
        btnShare.SetBounds(btnFw.Left - Ui.S(10) - Ui.S(140), by, Ui.S(140), barH);
        lblFoot.SetBounds(m, by, Math.Max(Ui.S(100), btnShare.Left - m - Ui.S(12)), barH);

        int p = Ui.S(22);
        lblCodeTitle.Location = new Point(p, Ui.S(20));
        lblCode.Location = new Point(p - Ui.S(2), Ui.S(40));
        btnCopy.SetBounds(leftW - p - Ui.S(100), Ui.S(52), Ui.S(100), Ui.S(38));
        lblAddr.SetBounds(p, Ui.S(108), leftW - 2 * p, Ui.S(44));
        lblHelp.SetBounds(p, Ui.S(156), leftW - 2 * p, Ui.S(48));

        lblMachTitle.Location = new Point(p, Ui.S(20));
        list.SetBounds(Ui.S(18), Ui.S(52), leftW - Ui.S(36), cMachines.Height - Ui.S(70));

        int mw = cMap.Width;
        lblMapTitle.Location = new Point(p, Ui.S(24));
        int ty = Ui.S(14), th = Ui.S(34);
        btnDel.SetBounds(mw - p - Ui.S(78), ty, Ui.S(78), th);
        btnNew.SetBounds(btnDel.Left - Ui.S(8) - Ui.S(64), ty, Ui.S(64), th);
        btnNext.SetBounds(btnNew.Left - Ui.S(16) - Ui.S(36), ty, Ui.S(36), th);
        lblProfile.SetBounds(btnNext.Left - Ui.S(190), ty, Ui.S(190), th);
        btnPrev.SetBounds(lblProfile.Left - Ui.S(36), ty, Ui.S(36), th);
        map.SetBounds(Ui.S(14), Ui.S(58), mw - Ui.S(28), cMap.Height - Ui.S(58) - Ui.S(62));
        lblHint.SetBounds(p, cMap.Height - Ui.S(54), mw - 2 * p, Ui.S(44));
    }
}
