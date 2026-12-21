using System;
using System.Drawing;
using System.Threading;
using System.Windows.Forms;

namespace MouseHub;

/// <summary>Janela "Diagnóstico de rede": testa busca, rota e conexão e mostra o resultado (dá para copiar).</summary>
sealed class DiagForm : Form
{
    readonly TextBox box = new TextBox { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, BorderStyle = BorderStyle.None, WordWrap = true };
    readonly UiButton btnCopy = new UiButton { Text = "Copiar", Kind = BtnKind.Secondary };
    readonly UiButton btnClose = new UiButton { Text = "Fechar", Kind = BtnKind.Primary };
    readonly UiButton btnAgain = new UiButton { Text = "Testar de novo", Kind = BtnKind.Secondary };
    readonly string code, ip, last;
    bool running;

    public DiagForm(string code, string ip, string lastHost)
    {
        this.code = code; this.ip = ip; last = lastHost;
        Text = "Diagnóstico de rede"; BackColor = Theme.Bg; ForeColor = Theme.Text;
        FormBorderStyle = FormBorderStyle.SizableToolWindow; StartPosition = FormStartPosition.CenterParent; AutoScaleMode = AutoScaleMode.None;
        ClientSize = new Size(Ui.S(760), Ui.S(560)); MinimumSize = new Size(Ui.S(500), Ui.S(320));
        box.BackColor = Theme.Panel; box.ForeColor = Theme.Text; box.Font = Theme.Mono(9.5f);
        Controls.AddRange(new Control[] { box, btnCopy, btnAgain, btnClose });
        btnClose.Click += (s, e) => Close();
        btnCopy.Click += (s, e) => { try { Clipboard.SetText(box.Text); } catch { } };
        btnAgain.Click += (s, e) => Run();
        Shown += (s, e) => Run();
        Layout += (s, e) => DoLayout();
        DoLayout();
    }

    void DoLayout()
    {
        int m = Ui.S(14), bh = Ui.S(40);
        box.SetBounds(m, m, ClientSize.Width - 2 * m, ClientSize.Height - 3 * m - bh);
        int y = ClientSize.Height - m - bh;
        btnClose.SetBounds(ClientSize.Width - m - Ui.S(110), y, Ui.S(110), bh);
        btnAgain.SetBounds(btnClose.Left - Ui.S(10) - Ui.S(150), y, Ui.S(150), bh);
        btnCopy.SetBounds(btnAgain.Left - Ui.S(10) - Ui.S(110), y, Ui.S(110), bh);
    }

    void Add(string t)
    {
        if (IsDisposed || !IsHandleCreated) return;
        try { BeginInvoke(new Action(() => { box.AppendText(t + "\r\n"); })); } catch { }
    }

    void Run()
    {
        if (running) return;
        running = true; box.Clear();
        new Thread(() =>
        {
            try { NetUtil.Diagnose(code, ip, last, Add); }
            catch (Exception ex) { Add("Erro no diagnóstico: " + ex.Message); }
            Add("\r\n— fim —");
            try { BeginInvoke(new Action(() => { box.SelectionStart = 0; box.SelectionLength = 0; box.ScrollToCaret(); })); } catch { }
            running = false;
        }) { IsBackground = true, Name = "diag" }.Start();
    }
}
