using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

namespace MouseHub;

sealed class HeaderBar : Control
{
    public readonly Pill Status = new Pill();
    public readonly UiButton Update = new UiButton { Kind = BtnKind.Primary, Visible = false, Font = Theme.F(9f, FontStyle.Bold) };
    public HeaderBar()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        BackColor = Theme.Bg;
        Controls.Add(Status); Controls.Add(Update);
        Status.Set("Pronto", Theme.Muted);
    }
    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        Status.Location = new Point(Width - Status.Width - Ui.S(24), (Height - Status.Height) / 2);
        Update.Size = new Size(TextRenderer.MeasureText(Update.Text, Update.Font).Width + Ui.S(36), Ui.S(32));
        Update.Location = new Point(Status.Left - Update.Width - Ui.S(12), (Height - Update.Height) / 2);
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics; Theme.Smooth(g);
        g.Clear(Theme.Bg);
        int s = Ui.S(34);
        Icons.Logo(g, new Rectangle(Ui.S(24), (Height - s) / 2, s, s));
        using (var f = Theme.F(13f, FontStyle.Bold))
            TextRenderer.DrawText(g, "Mouse Hub", f, new Rectangle(Ui.S(24) + s + Ui.S(12), 0, Ui.S(300), Height), Theme.Text, TextFormatFlags.VerticalCenter | TextFormatFlags.Left);
        using (var pen = new Pen(Theme.Border)) g.DrawLine(pen, 0, Height - 1, Width, Height - 1);
    }
}

sealed class MainForm : Form
{
    readonly Config cfg = Config.Load();
    readonly string[] args;
    readonly HeaderBar header = new HeaderBar();
    readonly Panel content = new Panel();
    readonly NotifyIcon tray = new NotifyIcon();
    bool exiting;

    public Config Cfg { get { return cfg; } }
    public bool SessionActive;

    public MainForm(string[] a)
    {
        args = a;
        Ui.K = DeviceDpi / 96f;
        Text = "Mouse Hub";
        AutoScaleMode = AutoScaleMode.None;
        BackColor = Theme.Bg; ForeColor = Theme.Text; Font = Theme.F(10f);
        ClientSize = new Size(Ui.S(980), Ui.S(660));
        MinimumSize = new Size(Ui.S(940), Ui.S(640));
        StartPosition = FormStartPosition.CenterScreen;
        Icon = Theme.AppIcon();

        header.Dock = DockStyle.Top; header.Height = Ui.S(64);
        content.Dock = DockStyle.Fill; content.BackColor = Theme.Bg;
        Controls.Add(content); Controls.Add(header);

        tray.Icon = Icon; tray.Text = "Mouse Hub";
        var menu = new ContextMenuStrip();
        menu.Items.Add("Abrir Mouse Hub", null, (s, e) => ShowMain());
        menu.Items.Add("Encerrar", null, (s, e) => { exiting = true; Close(); });
        tray.ContextMenuStrip = menu;
        tray.DoubleClick += (s, e) => ShowMain();
        tray.Visible = true;

        header.Update.Click += (s, e) => ApplyUpdate(true);
        Updater.Changed += () => { if (IsHandleCreated && !IsDisposed) try { BeginInvoke(new Action(OnUpdate)); } catch { } };
        ShowHome();
        Shown += (s, e) => { Updater.Start(Arg("--update-url")); DevStart(); };
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        Ui.K = e.DeviceDpiNew / 96f;
        header.Height = Ui.S(64);
        header.PerformLayout();
        foreach (Control c in content.Controls) c.Invalidate(true);
    }

    public void SetStatus(string text, Color dot)
    {
        header.Status.Set(text, dot);
        header.PerformLayout();
    }

    void Show(Control v)
    {
        foreach (Control c in content.Controls.Cast<Control>().ToList()) { content.Controls.Remove(c); c.Dispose(); }
        v.Dock = DockStyle.Fill;
        content.Controls.Add(v);
    }

    public void ShowHome() { SessionActive = false; SetStatus("Pronto", Theme.Muted); Show(new HomeView(this)); OnUpdate(); }

    bool IsHome { get { return content.Controls.Count > 0 && content.Controls[0] is HomeView; } }
    System.Windows.Forms.Timer applyTimer;

    /// <summary>Mostra o botão "Atualizar" e, se o app está parado na tela inicial, instala sozinho.</summary>
    void OnUpdate()
    {
        bool ready = Updater.State == UpdateState.Ready;
        header.Update.Visible = ready;
        if (ready) { header.Update.Text = "Atualizar para v" + Updater.Latest; header.PerformLayout(); }
        if (ready && IsHome && !SessionActive && applyTimer == null)
        {
            SetStatus("Atualizando para v" + Updater.Latest + "…", Theme.Accent);
            applyTimer = new System.Windows.Forms.Timer { Interval = 2500 };
            applyTimer.Tick += (s, e) => { applyTimer.Stop(); applyTimer.Dispose(); applyTimer = null; if (IsHome && !SessionActive) ApplyUpdate(false); else SetStatus("Pronto", Theme.Muted); };
            applyTimer.Start();
        }
    }

    void ApplyUpdate(bool ask)
    {
        if (ask && SessionActive && MessageBox.Show(this, "Atualizar agora encerra a sessão atual. Continuar?", "Mouse Hub", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        var err = Updater.Apply(args);
        if (err != null) { SetStatus("Falha ao atualizar", Theme.Danger); MessageBox.Show(this, err, "Mouse Hub", MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }
        exiting = true; SessionActive = false; Close();
    }
    // ---------------------------------------------------------------- compartilhamento (ajudantes de UI)

    T OnUi<T>(Func<T> f)
    {
        if (IsDisposed || !IsHandleCreated) return default(T);
        if (InvokeRequired) { try { return (T)Invoke(f); } catch { return default(T); } }
        return f();
    }

    public string GetClip()
    {
        return OnUi(() =>
        {
            for (int i = 0; i < 6; i++)
                try { return Clipboard.ContainsText() ? Clipboard.GetText() : ""; } catch { Thread.Sleep(50); }
            return "";
        }) ?? "";
    }

    public void SetClip(string s)
    {
        OnUi(() =>
        {
            for (int i = 0; i < 6; i++)
                try { Clipboard.SetText(s, TextDataFormat.UnicodeText); return true; } catch { Thread.Sleep(50); }
            return false;
        });
    }

    static readonly string[] Risky = { ".exe", ".msi", ".bat", ".cmd", ".ps1", ".vbs", ".js", ".jar", ".scr", ".com", ".lnk", ".reg", ".dll" };

    public bool AskFile(string from, string name, long size)
    {
        if (DevShare.AutoAccept) return true;
        return OnUi(() =>
        {
            Balloon(from + " quer enviar um arquivo: " + name);
            bool risky = Risky.Contains(System.IO.Path.GetExtension(name).ToLowerInvariant());
            var text = "“" + from + "” quer enviar este arquivo para este computador:\n\n" + name + "  (" + ShareService.Fmt(size) + ")\n\n" +
                       (risky ? "⚠ É um arquivo executável. Só aceite se você esperava por ele.\n\n" : "") +
                       "Será salvo em Downloads\\MouseHub. Receber?";
            return MessageBox.Show(text, "Mouse Hub — receber arquivo", MessageBoxButtons.YesNo,
                risky ? MessageBoxIcon.Warning : MessageBoxIcon.Question, risky ? MessageBoxDefaultButton.Button2 : MessageBoxDefaultButton.Button1,
                (MessageBoxOptions)0x40000 /* MB_TOPMOST */) == DialogResult.Yes;
        });
    }

    public void Balloon(string text)
    {
        if (IsDisposed || !IsHandleCreated) return;
        try { BeginInvoke(new Action(() => tray.ShowBalloonTip(4000, "Mouse Hub", text, ToolTipIcon.Info))); } catch { }
    }

    ShareForm shareForm;
    public void ShowShare(ShareService svc, AudioService audio, MirrorService mirror, string hint)
    {
        if (shareForm != null && !shareForm.IsDisposed) { shareForm.Activate(); return; }
        shareForm = new ShareForm(this, svc, audio, mirror, hint);
        shareForm.FormClosed += (s, e) => shareForm = null;
        shareForm.Show(this);
    }
    public void CloseShare() { if (shareForm != null && !shareForm.IsDisposed) shareForm.Close(); shareForm = null; }

    public void ShowHost() { Show(new HostView(this)); }
    public void ShowJoin() { Show(new JoinView(this)); }

    void ShowMain() { Show(); WindowState = FormWindowState.Normal; Activate(); }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!exiting && SessionActive && e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            Hide();
            tray.ShowBalloonTip(3000, "Mouse Hub continua ativo", "A sessão segue em segundo plano. Clique no ícone da bandeja para abrir.", ToolTipIcon.Info);
            return;
        }
        foreach (Control c in content.Controls.Cast<Control>().ToList()) c.Dispose();
        tray.Visible = false; tray.Dispose();
        base.OnFormClosing(e);
    }

    // opções de desenvolvimento/teste: --start host|join --code X --ip Y --shot arquivo.png
    string Arg(string name) { var i = Array.IndexOf(args, name); return i >= 0 && i + 1 < args.Length ? args[i + 1] : null; }

    void DevStart()
    {
        var mode = Arg("--start");
        if (mode == "host") ShowHost();
        else if (mode == "join")
        {
            var jv = new JoinView(this); Show(jv);
            var nm = Arg("--name"); if (nm != null) jv.SetName(nm);
            var code = Arg("--code"); if (code != null) jv.AutoConnect(code, Arg("--ip"));
        }
        var shot = Arg("--shot");
        if (shot != null)
        {
            var delay = int.Parse(Arg("--delay") ?? "2500");
            var t = new System.Windows.Forms.Timer { Interval = delay };
            t.Tick += (s, e) =>
            {
                t.Stop();
                using (var bmp = new Bitmap(ClientSize.Width + 16, ClientSize.Height + 40))
                {
                    DrawToBitmap(bmp, new Rectangle(0, 0, bmp.Width, bmp.Height));
                    bmp.Save(shot, System.Drawing.Imaging.ImageFormat.Png);
                }
                exiting = true; SessionActive = false; Close();
            };
            t.Start();
        }
    }
}
