using System.Net.WebSockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using MouseHub.Protocol;
using static MouseHub.Agent.Native;

namespace MouseHub.Agent;

enum Edge { Right, Left, Top, Bottom }

record Machine(int Id, string Name, int W, int H);

/// <summary>
/// Máquina com o mouse/teclado físicos. Captura via hooks de baixo nível e mantém um cursor
/// virtual dentro da máquina remota atual. As bordas das telas são ligadas por "links"
/// (ex.: host.bottom=trabalho, trabalho.right=outro), formando o mapa da mesa.
/// </summary>
static class Host
{
    const uint VK_SCROLL = 0x91;
    const int Margin = 24;          // distância da borda ao voltar para o host
    const long CooldownMs = 300;    // evita "quicar" logo após uma troca de tela

    static readonly Channel<(byte target, InputMessage msg)> Queue = Channel.CreateUnbounded<(byte, InputMessage)>(
        new UnboundedChannelOptions { SingleReader = true, SingleWriter = true });
    static readonly Dictionary<uint, (uint scan, int ext)> keysDown = new();
    static readonly Dictionary<uint, uint> btnDown = new(); // flag de "down" -> flag de "up"
    static readonly HashSet<uint> hotSwallowed = new();
    static volatile Dictionary<int, Machine> roster = new();
    static Dictionary<(string node, Edge edge), string> links = new();
    static readonly List<(string name, string[] defs)> profiles = new();
    static string[] extraLinks = Array.Empty<string>();
    static int profileIdx = -1;

    static volatile int cur;        // 0 = controlando o próprio host; senão id da máquina remota
    static int lastId;
    static int vx, vy;              // cursor virtual na máquina remota atual
    static POINT anchor;            // onde o cursor físico fica "preso" enquanto remoto
    static long lastSwitch;
    static bool ctrl, alt;
    static HookProc? mouseProc, keyProc; // mantém referência viva (evita GC do delegate)

    // ---------------------------------------------------------------- início

    public static async Task Run(string server, string[] cliLinks, string? layoutName)
    {
        extraLinks = cliLinks;
        LoadProfiles(layoutName);
        BuildLinks();

        using var ws = new ClientWebSocket();
        await ws.ConnectAsync(new Uri($"{server}/ws?role=host"), default);
        var buf = new byte[64];
        var r = await ws.ReceiveAsync(buf, default);
        var code = Encoding.UTF8.GetString(buf, 0, r.Count).Replace("CODE:", "");
        Console.WriteLine($"\n  Código da sessão: {code}\n  Nas outras máquinas:  mousehub join {code} --name NOME\n");
        Console.WriteLine("  Ctrl+Alt+F1..F9 = ir direto à máquina N | ScrollLock = voltar/alternar | Ctrl+Alt+L = trocar layout | Ctrl+C = sair\n");

        _ = Task.Run(async () =>
        {
            var rb = new byte[1024];
            try
            {
                while (ws.State == WebSocketState.Open)
                {
                    var rr = await ws.ReceiveAsync(rb, default);
                    if (rr.MessageType == WebSocketMessageType.Close) break;
                    var txt = Encoding.UTF8.GetString(rb, 0, rr.Count);
                    if (txt.StartsWith("ROSTER:")) UpdateRoster(txt[7..]);
                }
            }
            catch { }
            Console.WriteLine("Conexão com o relay encerrada.");
            Environment.Exit(0);
        });

        _ = Task.Run(async () =>
        {
            var tmp = new byte[InputMessage.Size + 1];
            await foreach (var (t, m) in Queue.Reader.ReadAllAsync())
            {
                tmp[0] = t;
                m.WriteTo(tmp.AsSpan(1));
                try { await ws.SendAsync(tmp, WebSocketMessageType.Binary, true, default); }
                catch { Environment.Exit(1); }
            }
        });

        mouseProc = MouseHook; keyProc = KeyHook;
        var mod = GetModuleHandle(null);
        var hm = SetWindowsHookEx(WH_MOUSE_LL, mouseProc, mod, 0);
        var hk = SetWindowsHookEx(WH_KEYBOARD_LL, keyProc, mod, 0);
        if (hm == IntPtr.Zero || hk == IntPtr.Zero) { Console.WriteLine("Falha ao instalar hooks."); return; }

        Console.CancelKeyPress += (_, _) => { UnhookWindowsHookEx(hm); UnhookWindowsHookEx(hk); };
        while (GetMessage(out _, IntPtr.Zero, 0, 0) > 0) { } // loop de mensagens exigido pelos hooks
    }

    // ---------------------------------------------------------------- layout

    static void LoadProfiles(string? wanted)
    {
        foreach (var dir in new[] { Directory.GetCurrentDirectory(), AppContext.BaseDirectory })
        {
            var file = Path.Combine(dir, "layouts.json");
            if (!File.Exists(file)) continue;
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(file));
                foreach (var p in doc.RootElement.EnumerateObject())
                    profiles.Add((p.Name, p.Value.EnumerateArray().Select(e => e.GetString() ?? "").ToArray()));
                Console.WriteLine($"  Layouts carregados de {file}");
            }
            catch (Exception ex) { Console.WriteLine($"  layouts.json inválido: {ex.Message}"); }
            break;
        }
        if (profiles.Count == 0) return;
        profileIdx = wanted is null ? 0 : profiles.FindIndex(p => p.name.Equals(wanted, StringComparison.OrdinalIgnoreCase));
        if (profileIdx < 0) { Console.WriteLine($"  Layout '{wanted}' não existe; usando '{profiles[0].name}'."); profileIdx = 0; }
    }

    static Edge? ParseEdge(string s) => s.Trim().ToLowerInvariant() switch
    {
        "right" or "direita" => Edge.Right,
        "left" or "esquerda" => Edge.Left,
        "top" or "topo" or "cima" => Edge.Top,
        "bottom" or "baixo" => Edge.Bottom,
        _ => null,
    };

    static Edge Opp(Edge e) => e switch { Edge.Right => Edge.Left, Edge.Left => Edge.Right, Edge.Top => Edge.Bottom, _ => Edge.Top };

    /// <summary>Cada definição "a.borda=b" também cria o caminho de volta (b.borda-oposta=a).</summary>
    static void BuildLinks()
    {
        links = new();
        var defs = (profileIdx >= 0 ? profiles[profileIdx].defs : Array.Empty<string>()).Concat(extraLinks);
        foreach (var d in defs)
        {
            var eq = d.Split('=', 2);
            var dot = eq[0].LastIndexOf('.');
            if (eq.Length != 2 || dot < 0 || ParseEdge(eq[0][(dot + 1)..]) is not Edge e)
            {
                Console.WriteLine($"  Link ignorado (use no.borda=no): {d}");
                continue;
            }
            string a = eq[0][..dot].Trim().ToLowerInvariant(), b = eq[1].Trim().ToLowerInvariant();
            links[(a, e)] = b;
            links.TryAdd((b, Opp(e)), a);
        }
        Console.WriteLine(links.Count == 0
            ? "  Layout: (nenhum link) — borda direita do host leva à primeira máquina."
            : $"  Layout{(profileIdx >= 0 ? $" '{profiles[profileIdx].name}'" : "")}: " +
              string.Join(", ", links.OrderBy(k => k.Key.node).Select(k => $"{k.Key.node}.{k.Key.edge.ToString().ToLower()}→{k.Value}")));
    }

    static void CycleProfile()
    {
        if (profiles.Count < 2) return;
        profileIdx = (profileIdx + 1) % profiles.Count;
        BuildLinks();
    }

    static string? LinkName(string node, Edge e)
    {
        if (links.TryGetValue((node, e), out var n)) return n;
        if (links.Count == 0 && node == "host" && e == Edge.Right)
            return roster.Values.Where(m => m.W > 0).OrderBy(m => m.Id).FirstOrDefault()?.Name.ToLowerInvariant();
        return null;
    }

    static Machine? Find(string name) =>
        roster.Values.FirstOrDefault(m => m.W > 0 && m.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    // ---------------------------------------------------------------- roster

    static void UpdateRoster(string text)
    {
        var d = new Dictionary<int, Machine>();
        foreach (var part in text.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var kv = part.Split('=', 2);
            if (kv.Length != 2 || !int.TryParse(kv[0], out var id)) continue;
            var nm = kv[1].Split('|', 2);
            int w = 0, h = 0;
            if (nm.Length == 2) { var wh = nm[1].Split('x'); if (wh.Length == 2) { int.TryParse(wh[0], out w); int.TryParse(wh[1], out h); } }
            d[id] = new Machine(id, nm[0], w, h);
        }
        roster = d;
        Console.WriteLine(d.Count == 0 ? "Máquinas: (nenhuma conectada)"
            : "Máquinas: " + string.Join("   ", d.OrderBy(k => k.Key).Select(k => $"[F{k.Key}] {k.Value.Name} {(k.Value.W > 0 ? $"{k.Value.W}x{k.Value.H}" : "?")}")));
    }

    // ---------------------------------------------------------------- ações

    static long Now => Environment.TickCount64;
    static void Put(InputMessage m) => Queue.Writer.TryWrite(((byte)cur, m));
    static void PutPos() => Put(new(MsgType.Pos, vx, vy));

    static (int x, int y, int w, int h) Screen() =>
        (GetSystemMetrics(76), GetSystemMetrics(77), GetSystemMetrics(78), GetSystemMetrics(79));

    static void ReleaseHeld()
    {
        foreach (var (vk, k) in keysDown) Put(new(MsgType.Key, (int)vk, (int)k.scan, k.ext | 2));
        keysDown.Clear();
        foreach (var up in btnDown.Values) Put(new(MsgType.Mouse, (int)up, 0));
        btnDown.Clear();
    }

    static (int x, int y) EntryPoint(Edge entry, double f, int w, int h) => entry switch
    {
        Edge.Left => (2, (int)(f * (h - 1))),
        Edge.Right => (w - 3, (int)(f * (h - 1))),
        Edge.Top => ((int)(f * (w - 1)), 2),
        _ => ((int)(f * (w - 1)), h - 3),
    };

    static void Go(Machine m, int x, int y)
    {
        cur = m.Id; lastId = m.Id; vx = x; vy = y; lastSwitch = Now;
        PutPos();
        Console.WriteLine($"→ {m.Name} (F{m.Id})");
    }

    static void EnterFromHost(POINT pt, Edge e, Machine m)
    {
        var (x, y, w, h) = Screen();
        double f = e is Edge.Left or Edge.Right ? (pt.y - y) / (double)Math.Max(1, h - 1) : (pt.x - x) / (double)Math.Max(1, w - 1);
        f = Math.Clamp(f, 0, 1);
        anchor = pt;
        SetCursorPos(anchor.x, anchor.y);
        var (ex, ey) = EntryPoint(Opp(e), f, m.W, m.H);
        Go(m, ex, ey);
    }

    static void LeaveToHost(Edge hostEdge, double f)
    {
        ReleaseHeld();
        cur = 0; lastSwitch = Now;
        var (x, y, w, h) = Screen();
        switch (hostEdge)
        {
            case Edge.Left: SetCursorPos(x + Margin, y + (int)(f * (h - 1))); break;
            case Edge.Right: SetCursorPos(x + w - 1 - Margin, y + (int)(f * (h - 1))); break;
            case Edge.Top: SetCursorPos(x + (int)(f * (w - 1)), y + Margin); break;
            default: SetCursorPos(x + (int)(f * (w - 1)), y + h - 1 - Margin); break;
        }
        Console.WriteLine("→ host");
    }

    static void Leave()
    {
        ReleaseHeld();
        cur = 0; lastSwitch = Now;
        SetCursorPos(anchor.x, anchor.y);
        Console.WriteLine("→ host");
    }

    static void SelectMachine(int id)
    {
        if (!roster.TryGetValue(id, out var m) || m.W <= 0) return;
        if (cur != 0) ReleaseHeld(); else GetCursorPos(out anchor);
        Go(m, m.W / 2, m.H / 2);
    }

    static bool AtEdge(POINT p, Edge e)
    {
        var (x, y, w, h) = Screen();
        return e switch { Edge.Right => p.x >= x + w - 1, Edge.Left => p.x <= x, Edge.Top => p.y <= y, _ => p.y >= y + h - 1 };
    }

    static void RemoteMove(int dx, int dy)
    {
        if (!roster.TryGetValue(cur, out var m)) { Leave(); return; }
        vx += dx; vy += dy;
        Edge? crossed = vx < 0 ? Edge.Left : vx >= m.W ? Edge.Right : vy < 0 ? Edge.Top : vy >= m.H ? Edge.Bottom : null;
        if (crossed is Edge c && Now - lastSwitch >= CooldownMs)
        {
            double f = c is Edge.Left or Edge.Right ? vy / (double)Math.Max(1, m.H - 1) : vx / (double)Math.Max(1, m.W - 1);
            f = Math.Clamp(f, 0, 1);
            var name = LinkName(m.Name.ToLowerInvariant(), c);
            if (name == "host") { LeaveToHost(Opp(c), f); return; }
            if (name is not null && Find(name) is Machine next)
            {
                ReleaseHeld();
                var (ex, ey) = EntryPoint(Opp(c), f, next.W, next.H);
                Go(next, ex, ey);
                return;
            }
        }
        vx = Math.Clamp(vx, 0, m.W - 1); vy = Math.Clamp(vy, 0, m.H - 1);
        PutPos();
    }

    // ---------------------------------------------------------------- hooks

    static IntPtr MouseHook(int n, IntPtr w, IntPtr l)
    {
        if (n < 0) return CallNextHookEx(IntPtr.Zero, n, w, l);
        var s = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(l);
        if ((s.flags & 1) != 0) return CallNextHookEx(IntPtr.Zero, n, w, l); // ignora eventos injetados

        if (cur == 0)
        {
            if ((int)w == WM_MOUSEMOVE && Now - lastSwitch >= CooldownMs)
                foreach (var e in new[] { Edge.Right, Edge.Left, Edge.Bottom, Edge.Top })
                    if (AtEdge(s.pt, e) && LinkName("host", e) is string name && Find(name) is Machine m)
                    {
                        EnterFromHost(s.pt, e, m);
                        return (IntPtr)1;
                    }
            return CallNextHookEx(IntPtr.Zero, n, w, l);
        }

        if (!roster.ContainsKey(cur)) { Leave(); return CallNextHookEx(IntPtr.Zero, n, w, l); }

        switch ((int)w)
        {
            case WM_MOUSEMOVE:
                int dx = s.pt.x - anchor.x, dy = s.pt.y - anchor.y;
                if (dx != 0 || dy != 0) { SetCursorPos(anchor.x, anchor.y); RemoteMove(dx, dy); }
                break;
            case WM_LBUTTONDOWN: Btn(LEFTDOWN, 0, LEFTUP); break;
            case WM_LBUTTONUP: Btn(LEFTUP, 0); break;
            case WM_RBUTTONDOWN: Btn(RIGHTDOWN, 0, RIGHTUP); break;
            case WM_RBUTTONUP: Btn(RIGHTUP, 0); break;
            case WM_MBUTTONDOWN: Btn(MIDDLEDOWN, 0, MIDDLEUP); break;
            case WM_MBUTTONUP: Btn(MIDDLEUP, 0); break;
            case WM_XBUTTONDOWN: Btn(XDOWN, (int)(s.mouseData >> 16)); break;
            case WM_XBUTTONUP: Btn(XUP, (int)(s.mouseData >> 16)); break;
            case WM_MOUSEWHEEL: Btn(WHEEL, (short)(s.mouseData >> 16)); break;
            case WM_MOUSEHWHEEL: Btn(HWHEEL, (short)(s.mouseData >> 16)); break;
        }
        return (IntPtr)1; // engole o evento localmente
    }

    static void Btn(uint flags, int data, uint upFlag = 0)
    {
        if (upFlag != 0) btnDown[flags] = upFlag;
        else foreach (var k in btnDown.Where(kv => kv.Value == flags).Select(kv => kv.Key).ToList()) btnDown.Remove(k);
        Put(new(MsgType.Mouse, (int)flags, data));
    }

    static IntPtr KeyHook(int n, IntPtr w, IntPtr l)
    {
        if (n < 0) return CallNextHookEx(IntPtr.Zero, n, w, l);
        var s = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(l);
        if ((s.flags & 0x10) != 0) return CallNextHookEx(IntPtr.Zero, n, w, l); // injetado
        bool up = (s.flags & 0x80) != 0;

        if (s.vkCode is 0x11 or 0xA2 or 0xA3) ctrl = !up;
        if (s.vkCode is 0x12 or 0xA4 or 0xA5) alt = !up;
        if (s.vkCode is (>= 0x70 and <= 0x78) or 0x4C) // F1..F9 e L
        {
            if (!up && ctrl && alt)
            {
                hotSwallowed.Add(s.vkCode);
                if (s.vkCode == 0x4C) CycleProfile(); else SelectMachine((int)s.vkCode - 0x6F);
                return (IntPtr)1;
            }
            if (up && hotSwallowed.Remove(s.vkCode)) return (IntPtr)1;
        }

        if (s.vkCode == VK_SCROLL)
        {
            if (!up)
            {
                if (cur != 0) Leave();
                else
                {
                    var pick = roster.ContainsKey(lastId) ? lastId : roster.Count > 0 ? roster.Keys.Min() : 0;
                    if (pick != 0) SelectMachine(pick); else Console.WriteLine("Nenhuma máquina conectada.");
                }
            }
            return (IntPtr)1;
        }
        if (cur == 0) return CallNextHookEx(IntPtr.Zero, n, w, l);
        if (!roster.ContainsKey(cur)) { Leave(); return CallNextHookEx(IntPtr.Zero, n, w, l); }

        if (up) keysDown.Remove(s.vkCode); else keysDown[s.vkCode] = (s.scanCode, (int)(s.flags & 1));
        int c = ((s.flags & 1) != 0 ? 1 : 0) | (up ? 2 : 0);
        Put(new(MsgType.Key, (int)s.vkCode, (int)s.scanCode, c));
        return (IntPtr)1;
    }
}
