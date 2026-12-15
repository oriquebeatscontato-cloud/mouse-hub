using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace MouseHub;

enum BtnKind { Primary, Secondary, Danger, Ghost }

sealed class UiButton : Control
{
    public BtnKind Kind = BtnKind.Secondary;
    bool hover, down;

    public UiButton()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        Cursor = Cursors.Hand;
        Font = Theme.F(10f, FontStyle.Bold);
        Size = new Size(120, 40);
    }

    protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { hover = false; down = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseDown(MouseEventArgs e) { down = true; Invalidate(); base.OnMouseDown(e); }
    protected override void OnMouseUp(MouseEventArgs e) { down = false; Invalidate(); base.OnMouseUp(e); }
    protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }
    protected override void OnTextChanged(EventArgs e) { Invalidate(); base.OnTextChanged(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics; Theme.Smooth(g);
        g.Clear(Parent != null ? Parent.BackColor : Theme.Bg);
        Color fill, text = Theme.Text, border = Color.Empty;
        switch (Kind)
        {
            case BtnKind.Primary: fill = down ? Color.FromArgb(60, 115, 225) : hover ? Theme.AccentHi : Theme.Accent; text = Color.White; break;
            case BtnKind.Danger: fill = down ? Color.FromArgb(120, 40, 50) : hover ? Color.FromArgb(90, 34, 42) : Color.FromArgb(62, 28, 34); text = Theme.Danger; border = Color.FromArgb(120, 50, 60); break;
            case BtnKind.Ghost: fill = hover ? Theme.Panel2 : Color.Transparent; text = Theme.Muted; break;
            default: fill = down ? Theme.Border : hover ? Color.FromArgb(40, 45, 56) : Theme.Panel2; border = Theme.Border; break;
        }
        if (!Enabled) { fill = Theme.Panel2; text = Color.FromArgb(90, 96, 110); border = Color.Empty; }
        var r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
        using (var path = Theme.Round(r, 9))
        {
            if (fill != Color.Transparent) using (var br = new SolidBrush(fill)) g.FillPath(br, path);
            if (border != Color.Empty) using (var pen = new Pen(border)) g.DrawPath(pen, path);
        }
        TextRenderer.DrawText(g, Text, Font, ClientRectangle, text, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
    }
}

sealed class Card : Panel
{
    public int Radius = 14;
    public Card()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        BackColor = Theme.Panel;
    }
    protected override void OnPaintBackground(PaintEventArgs e) { e.Graphics.Clear(Parent != null ? Parent.BackColor : Theme.Bg); }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics; Theme.Smooth(g);
        var r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
        using (var path = Theme.Round(r, Radius))
        using (var br = new SolidBrush(Theme.Panel))
        using (var pen = new Pen(Theme.Border))
        { g.FillPath(br, path); g.DrawPath(pen, path); }
    }
}

sealed class Pill : Control
{
    public Color Dot = Theme.Muted;
    public Pill()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        Font = Theme.F(9f, FontStyle.Bold); Height = Ui.S(30);
    }
    public void Set(string text, Color dot)
    {
        Text = text; Dot = dot;
        var w = TextRenderer.MeasureText(text, Font).Width + Ui.S(44);
        Width = Math.Max(60, w);
        Invalidate();
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics; Theme.Smooth(g);
        g.Clear(Parent != null ? Parent.BackColor : Theme.Bg);
        var r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
        using (var path = Theme.Round(r, Height / 2f))
        using (var br = new SolidBrush(Theme.Panel2))
        using (var pen = new Pen(Theme.Border)) { g.FillPath(br, path); g.DrawPath(pen, path); }
        using (var br = new SolidBrush(Dot)) g.FillEllipse(br, Ui.S(12), Height / 2f - Ui.S(4), Ui.S(8), Ui.S(8));
        TextRenderer.DrawText(g, Text, Font, new Rectangle(Ui.S(26), 0, Width - Ui.S(30), Height), Theme.Text, TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.SingleLine);
    }
}

sealed class Field : Control
{
    public readonly TextBox Box;
    bool focus;
    public Field()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        Box = new TextBox { BorderStyle = BorderStyle.None, BackColor = Theme.Panel2, ForeColor = Theme.Text, Font = Theme.F(12f) };
        Controls.Add(Box);
        Box.Enter += (s, e) => { focus = true; Invalidate(); };
        Box.Leave += (s, e) => { focus = false; Invalidate(); };
        Height = 44;
    }
    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        Box.Left = Ui.S(14); Box.Width = Math.Max(10, Width - Ui.S(28));
        Box.Top = (Height - Box.Height) / 2;
    }
    protected override void OnFontChanged(EventArgs e) { base.OnFontChanged(e); Box.Font = Font; PerformLayout(); }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics; Theme.Smooth(g);
        g.Clear(Parent != null ? Parent.BackColor : Theme.Bg);
        var r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
        using (var path = Theme.Round(r, 9))
        using (var br = new SolidBrush(Theme.Panel2))
        using (var pen = new Pen(focus ? Theme.Accent : Theme.Border, focus ? 1.5f : 1f)) { g.FillPath(br, path); g.DrawPath(pen, path); }
    }
}

sealed class MachineRow { public int Id; public string Name, Sub; public bool Active; }

sealed class MachineList : Control
{
    public List<MachineRow> Rows = new List<MachineRow>();
    public string Empty = "";
    public MachineList()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics; Theme.Smooth(g);
        g.Clear(Parent != null ? Parent.BackColor : Theme.Panel);
        if (Rows.Count == 0)
        {
            TextRenderer.DrawText(g, Empty, Theme.F(9.5f), new Rectangle(0, 0, Width, Height), Theme.Muted, TextFormatFlags.WordBreak | TextFormatFlags.Left | TextFormatFlags.Top);
            return;
        }
        int y = 0, rh = Ui.S(54);
        using (var nameF = Theme.F(10.5f, FontStyle.Bold)) using (var subF = Theme.F(8.5f)) using (var badgeF = Theme.F(8.5f, FontStyle.Bold))
        foreach (var row in Rows)
        {
            var r = new RectangleF(0.5f, y + 0.5f, Width - 1.5f, rh);
            using (var path = Theme.Round(r, 10))
            using (var br = new SolidBrush(row.Active ? Theme.AccentDim : Theme.Panel2))
            using (var pen = new Pen(row.Active ? Theme.Accent : Theme.Border)) { g.FillPath(br, path); g.DrawPath(pen, path); }
            using (var br = new SolidBrush(Theme.Ok)) g.FillEllipse(br, Ui.S(14), y + rh / 2 - Ui.S(5), Ui.S(10), Ui.S(10));
            var tag = row.Active ? "ATIVA" : "F" + row.Id;
            var tw = TextRenderer.MeasureText(tag, badgeF).Width + Ui.S(18);
            TextRenderer.DrawText(g, row.Name, nameF, new Rectangle(Ui.S(34), y + Ui.S(7), Width - Ui.S(60) - tw, Ui.S(22)), Theme.Text, TextFormatFlags.Left | TextFormatFlags.EndEllipsis);
            TextRenderer.DrawText(g, row.Sub, subF, new Rectangle(Ui.S(34), y + Ui.S(29), Width - Ui.S(60) - tw, Ui.S(18)), Theme.Muted, TextFormatFlags.Left | TextFormatFlags.EndEllipsis);
            var tr = new RectangleF(Width - tw - Ui.S(12), y + (rh - Ui.S(24)) / 2f, tw, Ui.S(24));
            using (var path = Theme.Round(tr, 7))
            using (var br = new SolidBrush(row.Active ? Theme.Accent : Theme.Bg)) g.FillPath(br, path);
            TextRenderer.DrawText(g, tag, badgeF, Rectangle.Round(tr), row.Active ? Color.White : Theme.Muted, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            y += rh + Ui.S(8);
        }
    }
}

/// <summary>Janelinha simples (tema escuro) para pedir um texto.</summary>
sealed class PromptForm : Form
{
    readonly Field field = new Field();
    public static string Ask(IWin32Window owner, string title, string label, string initial)
    {
        using (var f = new PromptForm(title, label, initial))
            return f.ShowDialog(owner) == DialogResult.OK ? f.field.Box.Text.Trim() : null;
    }
    PromptForm(string title, string label, string initial)
    {
        Text = title; FormBorderStyle = FormBorderStyle.FixedDialog; StartPosition = FormStartPosition.CenterParent;
        MaximizeBox = false; MinimizeBox = false; ShowInTaskbar = false; BackColor = Theme.Bg; ForeColor = Theme.Text;
        AutoScaleMode = AutoScaleMode.Dpi; ClientSize = new Size(380, 170); Font = Theme.F(10f);
        Controls.Add(new Label { Text = label, AutoSize = true, Left = 20, Top = 18, ForeColor = Theme.Muted, BackColor = Theme.Bg });
        field.SetBounds(20, 46, 340, 44); field.Box.Text = initial; Controls.Add(field);
        var ok = new UiButton { Text = "OK", Kind = BtnKind.Primary, Left = 150, Top = 112, Width = 100, Height = 38 };
        var cancel = new UiButton { Text = "Cancelar", Left = 260, Top = 112, Width = 100, Height = 38 };
        ok.Click += (s, e) => { DialogResult = DialogResult.OK; };
        cancel.Click += (s, e) => { DialogResult = DialogResult.Cancel; };
        Controls.Add(ok); Controls.Add(cancel);
        AcceptButton = null;
        field.Box.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) { DialogResult = DialogResult.OK; e.SuppressKeyPress = true; } };
        Shown += (s, e) => { field.Box.Focus(); field.Box.SelectAll(); };
    }
}
