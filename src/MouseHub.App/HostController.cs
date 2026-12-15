using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using static MouseHub.Native;

namespace MouseHub;

enum Edge { Right, Left, Top, Bottom }

/// <summary>
/// Captura o mouse/teclado físicos (hooks de baixo nível, em thread própria para não depender da interface)
/// e mantém um cursor virtual dentro da máquina remota atual. As bordas são ligadas pelo mapa (grade).
/// </summary>
sealed class HostController
{
    const uint VK_SCROLL = 0x91;
    const int Margin = 24;
    const long CooldownMs = 300;

    readonly HostServer server;
    public event Action<string> Notice;
    public event Action ActiveChanged;
    public event Action CycleProfile;
    public event Action<bool> ShareHotkey;   // true = enviar o texto copiado; false = trazer o texto de lá

    // Mapa: célula (x,y) de cada máquina; o host fica em (0,0). Trocado inteiro pela interface.
    volatile Dictionary<string, Point> cells = new Dictionary<string, Point>(StringComparer.OrdinalIgnoreCase);

    ClientConn curConn;                 // máquina remota atual (null = controlando o host)
    volatile int cur;                   // id (0 = host); lido pela interface
    int lastId;
    int vx, vy;
    POINT anchor;                       // onde o cursor físico fica preso enquanto remoto (centro da tela principal)
    POINT entryPt;                      // onde o cursor estava ao sair do host
    long settleUntil;                   // ignora movimentos pendentes logo após a troca
    long lastSwitch;
    bool ctrl, alt;
    readonly HashSet<uint> hotSwallowed = new HashSet<uint>();
    readonly Dictionary<uint, KeyValuePair<uint, int>> keysDown = new Dictionary<uint, KeyValuePair<uint, int>>();
    readonly Dictionary<uint, uint> btnDown = new Dictionary<uint, uint>();
    HookProc mouseProc, keyProc;
    Thread thread; uint threadId;

    public int CurrentId { get { return cur; } }

    public HostController(HostServer s) { server = s; }

    public void SetLayout(Dictionary<string, Point> c)
    {
        cells = new Dictionary<string, Point>(c, StringComparer.OrdinalIgnoreCase);
    }

    public void Start()
    {
        if (Program.NoHooks) return;
        thread = new Thread(HookLoop) { IsBackground = true, Name = "hooks" };
        thread.Start();
    }

    public void Stop()
    {
        if (thread == null) return;
        for (int i = 0; i < 20 && thread.IsAlive; i++)
        {
            if (threadId != 0) PostThreadMessage(threadId, WM_QUIT, UIntPtr.Zero, IntPtr.Zero);
            thread.Join(100);
        }
        thread = null;
    }

    void Say(string s) { var h = Notice; if (h != null) h(s); }

    void HookLoop()
    {
        threadId = GetCurrentThreadId();
        mouseProc = MouseHook; keyProc = KeyHook;
        var mod = GetModuleHandle(null);
        var hm = SetWindowsHookEx(WH_MOUSE_LL, mouseProc, mod, 0);
        var hk = SetWindowsHookEx(WH_KEYBOARD_LL, keyProc, mod, 0);
        if (hm == IntPtr.Zero || hk == IntPtr.Zero) { Say("Não foi possível capturar o mouse/teclado."); return; }
        MSG m;
        while (GetMessage(out m, IntPtr.Zero, 0, 0) > 0) { }
        UnhookWindowsHookEx(hm); UnhookWindowsHookEx(hk);
        if (cur != 0) Leave();
    }

    // ---------------------------------------------------------------- mapa

    static Point Delta(Edge e) { return e == Edge.Right ? new Point(1, 0) : e == Edge.Left ? new Point(-1, 0) : e == Edge.Bottom ? new Point(0, 1) : new Point(0, -1); }
    static Edge Opp(Edge e) { return e == Edge.Right ? Edge.Left : e == Edge.Left ? Edge.Right : e == Edge.Top ? Edge.Bottom : Edge.Top; }

    /// <summary>Quem está do outro lado da borda: nome da máquina, "host" ou null.</summary>
    string Neighbor(string node, Edge e)
    {
        var c = cells; Point p;
        if (node == "host") p = Point.Empty; else if (!c.TryGetValue(node, out p)) return null;
        var d = Delta(e); var t = new Point(p.X + d.X, p.Y + d.Y);
        if (t.X == 0 && t.Y == 0) return "host";
        foreach (var kv in c) if (kv.Value == t) return kv.Key;
        return null;
    }

    static int Metric(int i) { return GetSystemMetrics(i); }
    static POINT Center() { return new POINT { x = Metric(0) / 2, y = Metric(1) / 2 }; }
    static Rectangle Screen() { return new Rectangle(Metric(76), Metric(77), Metric(78), Metric(79)); }

    // ---------------------------------------------------------------- ações

    static long Now { get { return Environment.TickCount; } }
    void Put(InputMessage m) { var c = curConn; if (c != null) c.Send(Wire.BuildInput(m)); }
    void PutPos() { Put(new InputMessage(MsgType.Pos, vx, vy)); }

    void ReleaseHeld()
    {
        foreach (var kv in keysDown) Put(new InputMessage(MsgType.Key, (int)kv.Key, (int)kv.Value.Key, kv.Value.Value | 2));
        keysDown.Clear();
        foreach (var up in btnDown.Values) Put(new InputMessage(MsgType.Mouse, (int)up, 0));
        btnDown.Clear();
    }

    static Point EntryPoint(Edge entry, double f, int w, int h)
    {
        switch (entry)
        {
            case Edge.Left: return new Point(2, (int)(f * (h - 1)));
            case Edge.Right: return new Point(w - 3, (int)(f * (h - 1)));
            case Edge.Top: return new Point((int)(f * (w - 1)), 2);
            default: return new Point((int)(f * (w - 1)), h - 3);
        }
    }

    static double Clamp01(double v) { return v < 0 ? 0 : v > 1 ? 1 : v; }

    void Go(ClientConn m, int x, int y)
    {
        var prev = curConn;
        if (prev != null && prev != m) prev.Send(Wire.BuildText(FrameType.Active, "0"));
        curConn = m; cur = m.Id; lastId = m.Id; vx = x; vy = y; lastSwitch = Now;
        m.Send(Wire.BuildText(FrameType.Active, "1"));
        PutPos();
        var h = ActiveChanged; if (h != null) h();
    }

    void EnterFromHost(POINT pt, Edge e, ClientConn m)
    {
        var s = Screen();
        double f = e == Edge.Left || e == Edge.Right ? (pt.y - s.Y) / (double)Math.Max(1, s.Height - 1) : (pt.x - s.X) / (double)Math.Max(1, s.Width - 1);
        // Preso no centro (e não na borda): na borda o Windows corta o movimento naquela direção
        // e o cursor virtual escorregava para o lado oposto.
        entryPt = pt; anchor = Center();
        SetCursorPos(anchor.x, anchor.y);
        settleUntil = Now + 40;
        var p = EntryPoint(Opp(e), Clamp01(f), m.W, m.H);
        Go(m, p.X, p.Y);
    }

    void LeaveToHost(Edge hostEdge, double f)
    {
        ReleaseHeld();
        EndRemote();
        var s = Screen();
        switch (hostEdge)
        {
            case Edge.Left: SetCursorPos(s.X + Margin, s.Y + (int)(f * (s.Height - 1))); break;
            case Edge.Right: SetCursorPos(s.X + s.Width - 1 - Margin, s.Y + (int)(f * (s.Height - 1))); break;
            case Edge.Top: SetCursorPos(s.X + (int)(f * (s.Width - 1)), s.Y + Margin); break;
            default: SetCursorPos(s.X + (int)(f * (s.Width - 1)), s.Y + s.Height - 1 - Margin); break;
        }
    }

    void Leave()
    {
        ReleaseHeld();
        EndRemote();
        SetCursorPos(entryPt.x, entryPt.y);
    }

    void EndRemote()
    {
        var c = curConn;
        if (c != null) c.Send(Wire.BuildText(FrameType.Active, "0"));
        curConn = null; cur = 0; lastSwitch = Now;
        var h = ActiveChanged; if (h != null) h();
    }

    void SelectMachine(int id)
    {
        var m = server.Get(id);
        if (m == null || m.W <= 0) return;
        if (curConn != null) ReleaseHeld();
        else { GetCursorPos(out entryPt); anchor = Center(); SetCursorPos(anchor.x, anchor.y); settleUntil = Now + 40; }
        Go(m, m.W / 2, m.H / 2);
    }

    static bool AtEdge(POINT p, Edge e)
    {
        var s = Screen();
        return e == Edge.Right ? p.x >= s.Right - 1 : e == Edge.Left ? p.x <= s.X : e == Edge.Top ? p.y <= s.Y : p.y >= s.Bottom - 1;
    }

    void RemoteMove(int dx, int dy)
    {
        var m = curConn;
        vx += dx; vy += dy;
        Edge? crossed = vx < 0 ? Edge.Left : vx >= m.W ? Edge.Right : vy < 0 ? Edge.Top : vy >= m.H ? Edge.Bottom : (Edge?)null;
        if (crossed.HasValue && Now - lastSwitch >= CooldownMs)
        {
            var c = crossed.Value;
            double f = c == Edge.Left || c == Edge.Right ? vy / (double)Math.Max(1, m.H - 1) : vx / (double)Math.Max(1, m.W - 1);
            f = Clamp01(f);
            var name = Neighbor(m.Name, c);
            if (name == "host") { LeaveToHost(Opp(c), f); return; }
            var next = name == null ? null : server.Find(name);
            if (next != null)
            {
                ReleaseHeld();
                var p = EntryPoint(Opp(c), f, next.W, next.H);
                Go(next, p.X, p.Y);
                return;
            }
        }
        vx = Injector.Clamp(vx, 0, m.W - 1); vy = Injector.Clamp(vy, 0, m.H - 1);
        PutPos();
    }

    // ---------------------------------------------------------------- hooks

    IntPtr MouseHook(int n, IntPtr w, IntPtr l)
    {
        if (n < 0) return CallNextHookEx(IntPtr.Zero, n, w, l);
        var s = (MSLLHOOKSTRUCT)Marshal.PtrToStructure(l, typeof(MSLLHOOKSTRUCT));
        if ((s.flags & 1) != 0) return CallNextHookEx(IntPtr.Zero, n, w, l); // injetado

        if (curConn == null)
        {
            if ((int)w == WM_MOUSEMOVE && Now - lastSwitch >= CooldownMs)
            {
                foreach (var e in new[] { Edge.Right, Edge.Left, Edge.Bottom, Edge.Top })
                {
                    if (!AtEdge(s.pt, e)) continue;
                    var name = Neighbor("host", e);
                    var m = name == null || name == "host" ? null : server.Find(name);
                    if (m != null) { EnterFromHost(s.pt, e, m); return (IntPtr)1; }
                }
            }
            return CallNextHookEx(IntPtr.Zero, n, w, l);
        }

        if (!curConn.Alive) { Leave(); return CallNextHookEx(IntPtr.Zero, n, w, l); }

        switch ((int)w)
        {
            case WM_MOUSEMOVE:
                int dx = s.pt.x - anchor.x, dy = s.pt.y - anchor.y;
                if (dx != 0 || dy != 0)
                {
                    SetCursorPos(anchor.x, anchor.y);
                    if (Now < settleUntil) break; // eventos que já estavam na fila antes de prender o cursor
                    RemoteMove(Injector.Clamp(dx, -400, 400), Injector.Clamp(dy, -400, 400));
                }
                break;
            case WM_LBUTTONDOWN: Btn(LEFTDOWN, 0, LEFTUP); break;
            case WM_LBUTTONUP: Btn(LEFTUP, 0, 0); break;
            case WM_RBUTTONDOWN: Btn(RIGHTDOWN, 0, RIGHTUP); break;
            case WM_RBUTTONUP: Btn(RIGHTUP, 0, 0); break;
            case WM_MBUTTONDOWN: Btn(MIDDLEDOWN, 0, MIDDLEUP); break;
            case WM_MBUTTONUP: Btn(MIDDLEUP, 0, 0); break;
            case WM_XBUTTONDOWN: Btn(XDOWN, (int)(s.mouseData >> 16), 0); break;
            case WM_XBUTTONUP: Btn(XUP, (int)(s.mouseData >> 16), 0); break;
            case WM_MOUSEWHEEL: Btn(WHEEL, (short)(s.mouseData >> 16), 0); break;
            case WM_MOUSEHWHEEL: Btn(HWHEEL, (short)(s.mouseData >> 16), 0); break;
        }
        return (IntPtr)1;
    }

    void Btn(uint flags, int data, uint upFlag)
    {
        if (upFlag != 0) btnDown[flags] = upFlag;
        else foreach (var k in btnDown.Where(kv => kv.Value == flags).Select(kv => kv.Key).ToList()) btnDown.Remove(k);
        Put(new InputMessage(MsgType.Mouse, (int)flags, data));
    }

    IntPtr KeyHook(int n, IntPtr w, IntPtr l)
    {
        if (n < 0) return CallNextHookEx(IntPtr.Zero, n, w, l);
        var s = (KBDLLHOOKSTRUCT)Marshal.PtrToStructure(l, typeof(KBDLLHOOKSTRUCT));
        if ((s.flags & 0x10) != 0) return CallNextHookEx(IntPtr.Zero, n, w, l);
        bool up = (s.flags & 0x80) != 0;

        if (s.vkCode == 0x11 || s.vkCode == 0xA2 || s.vkCode == 0xA3) ctrl = !up;
        if (s.vkCode == 0x12 || s.vkCode == 0xA4 || s.vkCode == 0xA5) alt = !up;
        if ((s.vkCode >= 0x70 && s.vkCode <= 0x78) || s.vkCode == 0x4C || s.vkCode == 0x56 || s.vkCode == 0x42) // F1..F9, L, V, B
        {
            if (!up && ctrl && alt)
            {
                hotSwallowed.Add(s.vkCode);
                if (s.vkCode == 0x4C) { var h = CycleProfile; if (h != null) h(); }
                else if (s.vkCode == 0x56 || s.vkCode == 0x42) { var hs = ShareHotkey; if (hs != null) hs(s.vkCode == 0x56); }
                else SelectMachine((int)s.vkCode - 0x6F);
                return (IntPtr)1;
            }
            if (up && hotSwallowed.Remove(s.vkCode)) return (IntPtr)1;
        }

        if (s.vkCode == VK_SCROLL)
        {
            if (!up)
            {
                if (curConn != null) Leave();
                else
                {
                    var all = server.Snapshot();
                    var pick = all.FirstOrDefault(c => c.Id == lastId && c.W > 0) ?? all.Where(c => c.W > 0).OrderBy(c => c.Id).FirstOrDefault();
                    if (pick != null) SelectMachine(pick.Id); else Say("Nenhuma máquina conectada.");
                }
            }
            return (IntPtr)1;
        }
        if (curConn == null) return CallNextHookEx(IntPtr.Zero, n, w, l);
        if (!curConn.Alive) { Leave(); return CallNextHookEx(IntPtr.Zero, n, w, l); }

        if (up) keysDown.Remove(s.vkCode); else keysDown[s.vkCode] = new KeyValuePair<uint, int>(s.scanCode, (int)(s.flags & 1));
        int c2 = ((s.flags & 1) != 0 ? 1 : 0) | (up ? 2 : 0);
        Put(new InputMessage(MsgType.Key, (int)s.vkCode, (int)s.scanCode, c2));
        return (IntPtr)1;
    }
}
