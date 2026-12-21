using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Text;
using System.Threading;

namespace MouseHub;

/// <summary>
/// Espelhamento de janelas (opcional, só visualização). A máquina de origem só atende se estiver com <see cref="Allow"/> ligado
/// (desligado por padrão): lista as janelas abertas e, quando o visualizador escolhe uma, manda quadros JPEG dela.
/// </summary>
sealed class MirrorService : IDisposable
{
    const int ChunkData = 58000;

    public volatile bool Allow;
    public volatile bool AllowControl;      // deixa quem vê clicar e digitar na janela (desligado por padrão)
    public Func<int, byte, byte[], bool> Transmit = (d, t, b) => false;
    public Func<int, string> NameOf = id => "máquina " + id;
    public event Action<string> Info;
    public event Action<string> Attention;
    public event Action<int, List<WinInfo>> Listed;      // (id da máquina, janelas)
    public event Action<int, int, byte[]> Frame;          // (origem, fluxo, JPEG)
    public event Action<int, int, string> Status;         // (origem, fluxo, texto; "" = normal)
    public event Action Changed;

    sealed class Out { public bool CtlWarned; public int Viewer, Stream, MaxW = 1600, Fps = 10; public long Hwnd; public string Title = ""; public volatile bool Stop; }
    sealed class Asm { public uint Frame; public int Count, Got; public byte[][] Parts; }

    readonly object gate = new object();
    readonly Dictionary<long, Out> outs = new Dictionary<long, Out>();
    readonly HashSet<long> viewing = new HashSet<long>();
    readonly Dictionary<long, Asm> asm = new Dictionary<long, Asm>();
    public readonly Dictionary<long, byte[]> LastFrame = new Dictionary<long, byte[]>();   // só para testes
    int nextStream;

    static long Key(int peer, int stream) { return ((long)peer << 16) | (uint)(stream & 0xFFFF); }
    static byte[] U(string s) { return Encoding.UTF8.GetBytes(s); }
    void Say(string s) { var h = Info; if (h != null) h(s); }
    void Changed_() { var h = Changed; if (h != null) h(); }

    /// <summary>Descrições do que esta máquina está espelhando agora (para a tela).</summary>
    public string[] ActiveOut()
    {
        lock (gate) return outs.Values.Select(o => "“" + o.Title + "” → " + NameOf(o.Viewer)).ToArray();
    }

    // ------------------------------------------------------------------ lado de quem vê

    public bool RequestList(int dst)
    {
        if (!Transmit(dst, FrameType.WinReq, new byte[0])) { Say(NameOf(dst) + " não está conectada."); return false; }
        return true;
    }

    public int Start(int dst, WinInfo w)
    {
        int stream = (Interlocked.Increment(ref nextStream) & 0x7FFF) + 1;
        lock (gate) viewing.Add(Key(dst, stream));
        if (!Transmit(dst, FrameType.MirrorStart, U(stream + "|" + w.Handle + "|1600|10"))) { Say(NameOf(dst) + " não está conectada."); lock (gate) viewing.Remove(Key(dst, stream)); return -1; }
        Say("Espelhando “" + w.Title + "” de " + NameOf(dst) + ".");
        return stream;
    }

    public void Stop(int dst, int stream)
    {
        bool was; lock (gate) { was = viewing.Remove(Key(dst, stream)); asm.Remove(Key(dst, stream)); LastFrame.Remove(Key(dst, stream)); }
        if (was) Transmit(dst, FrameType.MirrorStop, U("v|" + stream));
    }

    // ------------------------------------------------------------------ controle remoto da janela

    /// <summary>Liga/desliga o controle e avisa quem está vendo (a janela espelhada liga o controle sozinha).</summary>
    public void SetControl(bool on)
    {
        AllowControl = on && Allow;
        List<Out> list; lock (gate) list = outs.Values.ToList();
        foreach (var o in list) SendStatus(o, "#ctl=" + (AllowControl ? 1 : 0));
    }

    /// <summary>tipo: 0 mover, 1 botão apertado, 2 botão solto, 3 roda, 4 tecla. a,b = posição 0..10000 na imagem.</summary>
    public void SendInput(int dst, int stream, byte kind, int a, int b, int c)
    {
        var d = new byte[15];
        BitConverter.GetBytes((ushort)stream).CopyTo(d, 0); d[2] = kind;
        BitConverter.GetBytes(a).CopyTo(d, 3); BitConverter.GetBytes(b).CopyTo(d, 7); BitConverter.GetBytes(c).CopyTo(d, 11);
        Transmit(dst, FrameType.MirrorInput, d);
    }

    void OnInput(int src, byte[] d)
    {
        if (d.Length < 15) return;
        int stream = BitConverter.ToUInt16(d, 0); byte kind = d[2];
        int a = BitConverter.ToInt32(d, 3), b = BitConverter.ToInt32(d, 7), c = BitConverter.ToInt32(d, 11);
        Out o; lock (gate) outs.TryGetValue(Key(src, stream), out o);
        if (o == null) return;
        if (!AllowControl)
        {
            if (!o.CtlWarned) { o.CtlWarned = true; SendStatus(o, "O controle está desligado nesta máquina (só visualização)."); Say(NameOf(src) + " tentou controlar a janela, mas o controle está desligado."); }
            return;
        }
        var h = (IntPtr)o.Hwnd;
        if (!WindowCapture.IsWindow(h)) return;
        if (kind == 4)
        {
            WindowCapture.Focus(h);
            if (Program.DryRun) { Log.W("mirror entrada: tecla vk=" + a + " scan=" + b + " flags=" + c); return; }
            Injector.Inject(new InputMessage(MsgType.Key, a, b, c));
            return;
        }
        var r = WindowCapture.FrameRect(h);
        int x = r.X + Math.Max(0, Math.Min(10000, a)) * (r.Width - 1) / 10000, y = r.Y + Math.Max(0, Math.Min(10000, b)) * (r.Height - 1) / 10000;
        if (kind == 1) WindowCapture.Focus(h);
        if (Program.DryRun) { Log.W("mirror entrada: tipo=" + kind + " c=" + c + " -> tela " + x + "," + y + " (janela " + r + ")"); return; }
        Injector.Inject(new InputMessage(MsgType.Pos, x - Native.GetSystemMetrics(76), y - Native.GetSystemMetrics(77)));
        if (kind == 1 || kind == 2)
        {
            bool down = kind == 1;
            uint f = c == 1 ? (down ? Native.RIGHTDOWN : Native.RIGHTUP) : c == 2 ? (down ? Native.MIDDLEDOWN : Native.MIDDLEUP) : (down ? Native.LEFTDOWN : Native.LEFTUP);
            Injector.Inject(new InputMessage(MsgType.Mouse, (int)f, 0));
        }
        else if (kind == 3) Injector.Inject(new InputMessage(MsgType.Mouse, (int)Native.WHEEL, c));
    }

    // ------------------------------------------------------------------ entrada de quadros

    public void Handle(byte type, int src, byte[] rest)
    {
        try
        {
            switch (type)
            {
                case FrameType.WinReq: OnReq(src); break;
                case FrameType.WinList: OnList(src, rest); break;
                case FrameType.MirrorStart: OnStart(src, rest); break;
                case FrameType.MirrorStop: OnStop(src, rest); break;
                case FrameType.Video: OnVideo(src, rest); break;
                case FrameType.MirrorInput: OnInput(src, rest); break;
            }
        }
        catch (Exception ex) { Log.W("mirror erro: " + ex.GetType().Name + " " + ex.Message); }
    }

    void Note(int dst, string t) { Transmit(dst, FrameType.Note, U(t)); }

    void OnReq(int src)
    {
        if (!Allow) { Note(src, "o espelhamento de janelas está desligado nesta máquina."); return; }
        var list = WindowCapture.List();
        var sb = new StringBuilder();
        foreach (var w in list)
        {
            var line = w.Handle + "|" + (w.Minimized ? 1 : 0) + "|" + w.Proc.Replace('|', ' ') + "|" + w.Title.Replace('\n', ' ') + "\n";
            if (Encoding.UTF8.GetByteCount(sb.ToString()) + Encoding.UTF8.GetByteCount(line) > 55000) break;
            sb.Append(line);
        }
        Transmit(src, FrameType.WinList, U(sb.ToString()));
        Say(NameOf(src) + " pediu a lista de janelas desta máquina.");
    }

    void OnList(int src, byte[] rest)
    {
        var res = new List<WinInfo>();
        foreach (var line in Encoding.UTF8.GetString(rest).Split('\n'))
        {
            var p = line.Split(new[] { '|' }, 4); long h;
            if (p.Length == 4 && long.TryParse(p[0], out h)) res.Add(new WinInfo { Handle = h, Minimized = p[1] == "1", Proc = p[2], Title = p[3] });
        }
        var l = Listed; if (l != null) l(src, res);
    }

    void OnStart(int src, byte[] rest)
    {
        var p = Encoding.UTF8.GetString(rest).Split('|');
        int stream, maxw = 1600, fps = 10; long hwnd;
        if (p.Length < 2 || !int.TryParse(p[0], out stream) || !long.TryParse(p[1], out hwnd)) return;
        if (p.Length > 2) int.TryParse(p[2], out maxw);
        if (p.Length > 3) int.TryParse(p[3], out fps);
        if (!Allow) { Note(src, "o espelhamento de janelas está desligado nesta máquina."); Transmit(src, FrameType.MirrorStop, U("s|" + stream)); return; }
        if (!WindowCapture.IsWindow((IntPtr)hwnd)) { Note(src, "essa janela não existe mais."); Transmit(src, FrameType.MirrorStop, U("s|" + stream)); return; }
        var title = WindowCapture.List().Where(w => w.Handle == hwnd).Select(w => w.Title).FirstOrDefault() ?? "janela";
        var o = new Out { Viewer = src, Stream = stream, Hwnd = hwnd, Title = title, MaxW = Math.Max(320, Math.Min(2400, maxw)), Fps = Math.Max(1, Math.Min(20, fps)) };
        lock (gate) { Out old; if (outs.TryGetValue(Key(src, stream), out old)) old.Stop = true; outs[Key(src, stream)] = o; }
        new Thread(() => Run(o)) { IsBackground = true, Name = "mirror-" + stream }.Start();
        Say("A janela “" + title + "” está sendo espelhada em " + NameOf(src) + ".");
        var a = Attention; if (a != null) a("A janela “" + title + "” está sendo espelhada em " + NameOf(src) + ".");
        Changed_();
    }

    void OnStop(int src, byte[] rest)
    {
        var p = Encoding.UTF8.GetString(rest).Split('|'); int stream;
        if (p.Length < 2 || !int.TryParse(p[1], out stream)) return;
        if (p[0] == "v")
        {
            Out o; lock (gate) { outs.TryGetValue(Key(src, stream), out o); }
            if (o != null) { o.Stop = true; Say(NameOf(src) + " parou de espelhar “" + o.Title + "”."); }
        }
        else
        {
            bool was; lock (gate) { was = viewing.Remove(Key(src, stream)); asm.Remove(Key(src, stream)); }
            if (was) { var s = Status; if (s != null) s(src, stream, "A janela foi fechada, ou o espelhamento foi encerrado em " + NameOf(src) + "."); }
        }
    }

    void OnVideo(int src, byte[] d)
    {
        if (d.Length < 8) return;
        int stream = BitConverter.ToUInt16(d, 0); uint frame = BitConverter.ToUInt32(d, 2); int idx = d[6], count = d[7];
        long key = Key(src, stream);
        lock (gate) if (!viewing.Contains(key)) return;
        if (count == 0)
        {
            var s = Status; if (s != null) s(src, stream, Encoding.UTF8.GetString(d, 8, d.Length - 8));
            return;
        }
        byte[] jpeg = null;
        lock (gate)
        {
            Asm a; asm.TryGetValue(key, out a);
            if (a == null || frame != a.Frame)
            {
                if (a != null && unchecked((int)(frame - a.Frame)) < 0) return;           // quadro velho
                a = new Asm { Frame = frame, Count = count, Parts = new byte[count][] }; asm[key] = a;
            }
            if (idx >= a.Count || a.Parts[idx] != null) return;
            a.Parts[idx] = new byte[d.Length - 8]; Buffer.BlockCopy(d, 8, a.Parts[idx], 0, d.Length - 8);
            if (++a.Got == a.Count)
            {
                jpeg = new byte[a.Parts.Sum(x => x.Length)]; int o = 0;
                foreach (var part in a.Parts) { Buffer.BlockCopy(part, 0, jpeg, o, part.Length); o += part.Length; }
                asm.Remove(key); LastFrame[key] = jpeg;
            }
        }
        if (jpeg != null) { var f = Frame; if (f != null) f(src, stream, jpeg); }
    }

    // ------------------------------------------------------------------ lado de quem mostra a janela

    bool SendChunks(Out o, uint frame, byte[] jpeg)
    {
        int count = (jpeg.Length + ChunkData - 1) / ChunkData;
        if (count > 255) return true;
        for (int i = 0; i < count; i++)
        {
            int n = Math.Min(ChunkData, jpeg.Length - i * ChunkData);
            var b = new byte[8 + n];
            BitConverter.GetBytes((ushort)o.Stream).CopyTo(b, 0); BitConverter.GetBytes(frame).CopyTo(b, 2); b[6] = (byte)i; b[7] = (byte)count;
            Buffer.BlockCopy(jpeg, i * ChunkData, b, 8, n);
            if (!Transmit(o.Viewer, FrameType.Video, b)) return false;
        }
        return true;
    }

    void SendStatus(Out o, string text)
    {
        var t = U(text); var b = new byte[8 + t.Length];
        BitConverter.GetBytes((ushort)o.Stream).CopyTo(b, 0); b[6] = 0; b[7] = 0; t.CopyTo(b, 8);
        Transmit(o.Viewer, FrameType.Video, b);
    }

    void Run(Out o)
    {
        var sw = Stopwatch.StartNew(); uint frame = 0; ulong last = 0; bool paused = false; int interval = 1000 / o.Fps; long lastCtl = -10000;
        string endMsg = null;
        try
        {
            while (!o.Stop)
            {
                long t0 = sw.ElapsedMilliseconds;
                if (t0 - lastCtl >= 2000) { lastCtl = t0; SendStatus(o, "#ctl=" + (AllowControl ? 1 : 0)); }   // quem vê fica sabendo se pode interagir
                var h = (IntPtr)o.Hwnd;
                if (!WindowCapture.IsWindow(h)) { endMsg = "A janela “" + o.Title + "” foi fechada."; Transmit(o.Viewer, FrameType.MirrorStop, U("s|" + o.Stream)); break; }
                if (!Allow) { endMsg = "Espelhamento desligado nesta máquina."; Transmit(o.Viewer, FrameType.MirrorStop, U("s|" + o.Stream)); break; }
                Bitmap bmp = null;
                try { bmp = WindowCapture.Grab(h, o.MaxW); } catch (Exception ex) { Log.W("mirror: captura falhou: " + ex.Message); }
                if (bmp == null)
                {
                    if (!paused) { SendStatus(o, "A janela está minimizada no outro computador."); paused = true; }
                    Thread.Sleep(250); continue;
                }
                using (bmp)
                {
                    if (paused) { paused = false; last = 0; SendStatus(o, ""); }
                    var hash = WindowCapture.Hash(bmp);
                    if (hash != last)
                    {
                        last = hash;
                        if (!SendChunks(o, ++frame, WindowCapture.ToJpeg(bmp, 72))) { endMsg = null; break; }
                    }
                }
                long wait = interval - (sw.ElapsedMilliseconds - t0);
                if (wait > 0) Thread.Sleep((int)wait);
            }
        }
        catch (Exception ex) { Log.W("mirror: " + ex.GetType().Name + " " + ex.Message); }
        finally
        {
            lock (gate) { Out cur; if (outs.TryGetValue(Key(o.Viewer, o.Stream), out cur) && cur == o) outs.Remove(Key(o.Viewer, o.Stream)); }
            if (endMsg != null) Say(endMsg);
            Changed_();
        }
    }

    // ------------------------------------------------------------------ controle

    /// <summary>Desligou "permitir espelhar": encerra tudo o que estava saindo.</summary>
    public void DisableAll()
    {
        Allow = false; AllowControl = false;
        lock (gate) foreach (var o in outs.Values) o.Stop = true;
    }

    public void PeerGone(int id)
    {
        List<int> ended = new List<int>();
        lock (gate)
        {
            foreach (var o in outs.Values.Where(x => x.Viewer == id)) o.Stop = true;
            foreach (var k in viewing.Where(k => (int)(k >> 16) == id).ToList()) { viewing.Remove(k); ended.Add((int)(k & 0xFFFF)); }
        }
        foreach (var s in ended) { var st = Status; if (st != null) st(id, s, NameOf(id) + " saiu da sessão."); }
    }

    /// <summary>A conexão com a sessão acabou (lado cliente).</summary>
    public void ResetAll()
    {
        List<long> v;
        lock (gate) { foreach (var o in outs.Values) o.Stop = true; v = viewing.ToList(); viewing.Clear(); }
        foreach (var k in v) { var st = Status; if (st != null) st((int)(k >> 16), (int)(k & 0xFFFF), "A conexão com a sessão acabou."); }
    }

    public void Dispose() { DisableAll(); ResetAll(); }
}
