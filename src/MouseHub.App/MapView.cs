using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

namespace MouseHub;

sealed class MapNode
{
    public string Name;
    public int X, Y;
    public bool IsHost, Online, Placed = true, Self, Active;
}

/// <summary>Mapa da mesa em grade. O host fica no centro (0,0); arraste as máquinas para onde elas estão.</summary>
sealed class MapView : Control
{
    public bool Editable;
    public List<MapNode> Nodes = new List<MapNode>();
    public event Action<MapNode> Edited;

    // colunas x = -2..2, linhas y = -1..2 (o host fica na segunda linha)
    public const int MinX = -2, MaxX = 2, MinY = -1, MaxY = 2;
    const int Cols = MaxX - MinX + 1, Rows = MaxY - MinY + 1;
    static int TrayH { get { return Ui.S(78); } }
    MapNode drag; Point dragPt;
    readonly ToolTip tip = new ToolTip();
    string tipText = "";

    public MapView()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
    }

    int GridH { get { return Height - (Editable ? TrayH : 0) - 6; } }
    int CH { get { int cw = CW0, ch = Math.Max(Ui.S(34), GridH / Rows); return Math.Min(ch, cw); } }
    int CW0 { get { return Math.Max(Ui.S(50), (Width - 6) / Cols); } }
    int CW { get { int ch = Math.Max(Ui.S(34), GridH / Rows); int cw = CW0; int max = (int)(ch * 1.75); return Math.Min(cw, Math.Max(max, ch)); } }
    Point Origin { get { return new Point((Width - Cols * CW) / 2, 3 + (GridH - Rows * CH) / 2); } }
    Rectangle CellRect(int x, int y) { var o = Origin; return new Rectangle(o.X + (x - MinX) * CW, o.Y + (y - MinY) * CH, CW, CH); }
    Rectangle TrayRect { get { return new Rectangle(0, Height - TrayH, Width, TrayH); } }

    bool CellAt(Point p, out int x, out int y)
    {
        var o = Origin; x = y = 0;
        if (p.X < o.X || p.Y < o.Y) return false;
        int cx = (p.X - o.X) / CW, cy = (p.Y - o.Y) / CH;
        if (cx >= Cols || cy >= Rows) return false;
        x = cx + MinX; y = cy + MinY; return true;
    }

    List<KeyValuePair<MapNode, Rectangle>> TrayChips()
    {
        var res = new List<KeyValuePair<MapNode, Rectangle>>();
        if (!Editable) return res;
        int x = Ui.S(14); int y = Height - TrayH + Ui.S(34);
        using (var f = Theme.F(9.5f, FontStyle.Bold))
            foreach (var n in Nodes.Where(n => !n.Placed && n != drag))
            {
                int w = TextRenderer.MeasureText(n.Name, f).Width + Ui.S(36);
                res.Add(new KeyValuePair<MapNode, Rectangle>(n, new Rectangle(x, y, w, Ui.S(34))));
                x += w + Ui.S(10);
            }
        return res;
    }

    MapNode NodeAt(Point p, bool draggableOnly)
    {
        foreach (var n in Nodes)
            if (n.Placed && (!draggableOnly || !n.IsHost) && CellRect(n.X, n.Y).Contains(p)) return n;
        foreach (var kv in TrayChips()) if (kv.Value.Contains(p)) return kv.Key;
        return null;
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (!Editable || e.Button != MouseButtons.Left) return;
        var n = NodeAt(e.Location, true);
        if (n != null) { drag = n; dragPt = e.Location; Capture = true; Invalidate(); }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (drag != null) { dragPt = e.Location; Invalidate(); return; }
        var n = NodeAt(e.Location, false);
        Cursor = Editable && n != null && !n.IsHost ? Cursors.SizeAll : Cursors.Default;
        var t = n == null ? "" : n.Name + (n.IsHost ? " (mouse + teclado)" : n.Online ? " — online" : " — offline");
        if (t != tipText) { tipText = t; tip.SetToolTip(this, t); }
    }

    bool Free(int x, int y, MapNode ignore)
    {
        if (x == 0 && y == 0) return false;
        return !Nodes.Any(n => n != ignore && n.Placed && n.X == x && n.Y == y);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (drag == null) return;
        var n = drag; drag = null; Capture = false;
        int cx, cy;
        if (TrayRect.Contains(e.Location)) { if (n.Placed) { n.Placed = false; var h = Edited; if (h != null) h(n); } }
        else if (CellAt(e.Location, out cx, out cy) && Free(cx, cy, n)) { n.X = cx; n.Y = cy; n.Placed = true; var h = Edited; if (h != null) h(n); }
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics; Theme.Smooth(g);
        g.Clear(Parent != null ? Parent.BackColor : Theme.Panel);

        for (int y = MinY; y <= MaxY; y++)
            for (int x = MinX; x <= MaxX; x++)
            {
                var r = CellRect(x, y); r.Inflate(-Ui.S(4), -Ui.S(4));
                bool valid = drag != null && Free(x, y, drag);
                bool over = valid && r.Contains(dragPt);
                using (var path = Theme.Round(r, 10))
                {
                    if (valid) using (var br = new SolidBrush(Color.FromArgb(over ? 60 : 22, Theme.Accent))) g.FillPath(br, path);
                    using (var pen = new Pen(valid ? Color.FromArgb(over ? 255 : 120, Theme.Accent) : Color.FromArgb(46, Theme.Border), 1f) { DashStyle = DashStyle.Dot })
                        g.DrawPath(pen, path);
                }
            }

        var placed = Nodes.Where(n => n.Placed && n != drag).ToList();
        using (var pen = new Pen(Theme.Accent, 3f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            foreach (var a in placed)
                foreach (var b in placed)
                {
                    if (a == b) continue;
                    var c = CellRect(a.X, a.Y);
                    if (b.X == a.X + 1 && b.Y == a.Y) g.DrawLine(pen, c.Right, c.Y + CH * 0.3f, c.Right, c.Bottom - CH * 0.3f);
                    if (b.Y == a.Y + 1 && b.X == a.X) g.DrawLine(pen, c.X + CW * 0.3f, c.Bottom, c.Right - CW * 0.3f, c.Bottom);
                }

        foreach (var n in placed) DrawNode(g, Rectangle.Inflate(CellRect(n.X, n.Y), -Ui.S(8), -Ui.S(8)), n, false, false);

        if (Editable)
        {
            var tr = TrayRect;
            using (var f = Theme.F(8.5f, FontStyle.Bold))
            {
                var label = Nodes.Any(n => !n.Placed && n != drag) ? "FORA DO MAPA — ARRASTE PARA A POSIÇÃO CERTA" : "ARRASTE AQUI PARA TIRAR UMA MÁQUINA DO MAPA";
                TextRenderer.DrawText(g, label, f, new Rectangle(Ui.S(14), tr.Y + Ui.S(8), tr.Width - Ui.S(28), Ui.S(18)), drag != null && tr.Contains(dragPt) ? Theme.Accent : Theme.Muted, TextFormatFlags.Left);
            }
            foreach (var kv in TrayChips()) DrawNode(g, kv.Value, kv.Key, true, false);
        }

        if (drag != null)
        {
            int w = CW - Ui.S(16), h = CH - Ui.S(16);
            DrawNode(g, new Rectangle(dragPt.X - w / 2, dragPt.Y - h / 2, w, h), drag, false, true);
        }
    }

    /// <summary>Maior fonte (até max) em que o texto cabe na largura; senão a menor, com reticências.</summary>
    static Font Fit(string text, float max, float min, int width, FontStyle st)
    {
        for (float s = max; s >= min; s -= 0.5f)
        {
            var f = Theme.F(s, st);
            if (TextRenderer.MeasureText(text, f).Width <= width) return f;
            f.Dispose();
        }
        return Theme.F(min, st);
    }

    void DrawNode(Graphics g, Rectangle r, MapNode n, bool chip, bool ghost)
    {
        int alpha = ghost ? 200 : 255;
        Color fill = n.IsHost ? Theme.AccentDim : n.Active ? Color.FromArgb(24, 70, 52) : Theme.Panel2;
        Color border = n.Self ? Theme.Accent : n.Active ? Theme.Ok : n.IsHost ? Color.FromArgb(70, 100, 170) : Theme.Border;
        using (var path = Theme.Round(r, 10))
        {
            using (var br = new SolidBrush(Color.FromArgb(alpha, fill))) g.FillPath(br, path);
            using (var pen = new Pen(Color.FromArgb(alpha, border), n.Self || n.Active ? 2f : 1f) { DashStyle = n.Online || n.IsHost ? DashStyle.Solid : DashStyle.Dash })
                g.DrawPath(pen, path);
        }
        using (var br = new SolidBrush(n.Online || n.IsHost ? Theme.Ok : Theme.Muted)) g.FillEllipse(br, r.X + Ui.S(9), r.Y + Ui.S(9), Ui.S(7), Ui.S(7));
        var textColor = n.Online || n.IsHost ? Theme.Text : Theme.Muted;
        if (chip)
        {
            using (var f = Theme.F(9.5f, FontStyle.Bold))
                TextRenderer.DrawText(g, n.Name, f, new Rectangle(r.X + Ui.S(22), r.Y, r.Width - Ui.S(26), r.Height), textColor, TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis);
            return;
        }
        string sub = n.IsHost ? "mouse + teclado" : n.Self ? "esta máquina" : n.Online ? "online" : "offline";
        int tw = r.Width - Ui.S(10);
        using (var f = Fit(n.Name, r.Height >= Ui.S(52) ? 10f : 8.5f, 7f, tw, FontStyle.Bold))
        using (var f2 = Theme.F(r.Height >= Ui.S(52) ? 8f : 7f))
        {
            int fh = TextRenderer.MeasureText("Ag", f).Height, sh = TextRenderer.MeasureText("Ag", f2).Height;
            int top = r.Y + (r.Height - fh - sh) / 2 + Ui.S(3);
            TextRenderer.DrawText(g, n.Name, f, new Rectangle(r.X + Ui.S(5), top, tw, fh), textColor, TextFormatFlags.HorizontalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
            TextRenderer.DrawText(g, sub, f2, new Rectangle(r.X + Ui.S(5), top + fh, tw, sh), Theme.Muted, TextFormatFlags.HorizontalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
        }
    }
}
