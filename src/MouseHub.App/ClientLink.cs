using System;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace MouseHub;

enum LinkState { Idle, Searching, Connecting, Connected, Reconnecting, Failed }

/// <summary>Lado "entrar na sessão": acha o host pelo código, conecta, injeta a entrada e recebe o mapa.</summary>
sealed class ClientLink
{
    public event Action<LinkState, string> StateChanged;
    public event Action<string> LayoutReceived;
    public event Action<bool> ActiveChanged;
    public event Action<byte, int, byte[]> ShareFrame;   // (tipo, id de origem, corpo)
    public event Action SessionEnded;

    /// <summary>Envia um quadro de compartilhamento para o host (id 0) ou, via host, para outro cliente.</summary>
    public bool SendShare(int dst, byte type, byte[] rest)
    {
        var body = new byte[2 + rest.Length];
        body[0] = (byte)dst; body[1] = (byte)Id;
        Buffer.BlockCopy(rest, 0, body, 2, rest.Length);
        var f = Wire.Build(type, body);
        try { lock (writeLock) { if (stream == null) return false; stream.Write(f, 0, f.Length); } return true; }
        catch { return false; }
    }

    public string HintIp = "";          // último principal que funcionou (tentado primeiro)
    public string HostIp = "";          // principal ao qual estamos conectados agora
    public string HostName = "";
    public string MyName = "";
    public int Id;

    Thread thread;
    volatile bool stop;
    TcpClient tcp;
    System.Net.Sockets.NetworkStream stream;
    readonly object writeLock = new object();

    string lastFail = "";

    void Set(LinkState s, string msg = "") { Log.C("estado " + s + " " + msg); var h = StateChanged; if (h != null) h(s, msg); }

    public void Start(string code, string name, string ip)
    {
        Stop();
        stop = false;
        MyName = name;
        thread = new Thread(() => Run(code, name, ip)) { IsBackground = true, Name = "client-link" };
        thread.Start();
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged += OnDisplayChanged;
    }

    public void Stop()
    {
        stop = true;
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged -= OnDisplayChanged;
        try { if (tcp != null) tcp.Close(); } catch { }
    }

    void OnDisplayChanged(object s, EventArgs e)
    {
        try
        {
            var f = Wire.BuildText(FrameType.Size, Screen());
            lock (writeLock) if (stream != null) stream.Write(f, 0, f.Length);
        }
        catch { }
    }

    static string Screen() { return Native.GetSystemMetrics(78) + "|" + Native.GetSystemMetrics(79); }

    void Run(string code, string name, string ip)
    {
        bool everConnected = false; int rounds = 0; IPEndPoint lastEp = null; IPAddress lastVia = null, via = null; bool useLast = true; string otherMsg = "";
        while (!stop)
        {
            IPEndPoint ep = null;
            if (!string.IsNullOrWhiteSpace(ip))
            {
                IPAddress addr;
                if (!IPAddress.TryParse(ip.Trim(), out addr)) { Set(LinkState.Failed, "Endereço IP inválido."); return; }
                ep = TryPorts(addr);
                if (ep == null) { Set(everConnected ? LinkState.Reconnecting : LinkState.Searching, "Sem resposta de " + ip); Thread.Sleep(2000); continue; }
            }
            else
            {
                rounds++;
                var msg = otherMsg.Length > 0 ? otherMsg : rounds >= 3 && !everConnected
                    ? "Ainda procurando na rede " + NetUtil.NetworksText() + ". Confira se o principal está na mesma rede (e se o código está certo), ou use “Avançado” e informe o IP do principal."
                    : "Procurando a sessão " + code + " na rede…";
                Set(everConnected ? LinkState.Reconnecting : LinkState.Searching, msg);
                if (lastEp != null && useLast) { ep = lastEp; via = lastVia; Log.W("tentando o endereço anterior " + ep); }   // rápido e não depende de broadcast
                else
                {
                    IPAddress hint; IPAddress.TryParse(HintIp ?? "", out hint);
                    ep = NetUtil.Discover(code, 3000, () => stop, hint, out via);
                    if (ep == null)
                    {
                        useLast = true;
                        var oh = NetUtil.OtherHost;
                        if (!string.IsNullOrEmpty(oh))
                        {
                            var q = oh.Split('|');
                            otherMsg = "Achei um principal em " + q[0] + (q.Length > 1 && q[1].Length > 0 ? " (" + q[1] + ")" : "") + ", mas o código da sessão não confere. Cancele e digite o código que está aparecendo agora no principal.";
                            Set(everConnected ? LinkState.Reconnecting : LinkState.Searching, otherMsg);
                        }
                        else otherMsg = "";
                        continue;
                    }
                }
                useLast = !useLast;                                    // se falhar, a próxima volta usa a descoberta
            }
            if (stop) return;

            Set(LinkState.Connecting, "Achei o principal em " + ep.Address + ". Conectando…");
            lastFail = "";
            bool fatal;
            bool ok = Session(ep, via, code, name, out fatal);
            if (ok) { everConnected = true; lastEp = ep; lastVia = via; useLast = true; }
            if (fatal) return;
            if (stop) return;
            Set(LinkState.Reconnecting, (everConnected ? "Conexão perdida. " : "Não consegui conectar em " + ep.Address + ":" + ep.Port + (lastFail.Length > 0 ? " (" + lastFail + ")" : "") + ". ") + "Tentando de novo…");
            Thread.Sleep(1500);
        }
    }

    static IPEndPoint TryPorts(IPAddress addr)
    {
        for (int p = NetUtil.FirstTcpPort; p <= NetUtil.LastTcpPort; p++)
        {
            try
            {
                string how;
                using (var t = NetUtil.ConnectRace(new IPEndPoint(addr, p), null, 700, out how))
                    if (t != null) return new IPEndPoint(addr, p);
            }
            catch { }
        }
        return null;
    }

    bool Session(IPEndPoint ep, IPAddress via, string code, string name, out bool fatal)
    {
        fatal = false;
        TcpClient t = null;
        try
        {
            string how;
            t = NetUtil.ConnectRace(ep, via, 3000, out how);
            if (t == null) { lastFail = "sem resposta na porta; firewall do principal ou VPN?"; Log.C("conexão TCP falhou para " + ep + " (todas as interfaces)"); return false; }
            Log.C("conexão TCP com " + ep + " pela " + how);
            t.NoDelay = true;
            NetUtil.KeepAlive(t.Client);
            tcp = t;
            var ns = t.GetStream();
            var hello = Wire.BuildText(FrameType.Hello, "MH2|" + code.ToUpperInvariant() + "|" + name + "|" + Screen());
            lock (writeLock) { stream = ns; ns.Write(hello, 0, hello.Length); }

            t.ReceiveTimeout = 5000;
            byte type; byte[] payload;
            if (!Wire.Read(ns, out type, out payload)) { lastFail = "o principal não respondeu"; return false; }
            if (type == FrameType.Error) { fatal = true; Set(LinkState.Failed, Encoding.UTF8.GetString(payload)); return false; }
            if (type != FrameType.Welcome) return false;
            var w = Encoding.UTF8.GetString(payload).Split('|');
            int id; int.TryParse(w[0], out id);
            Id = id; HostName = w.Length > 1 ? w[1] : ""; HostIp = ep.Address.ToString();
            if (w.Length > 2) MyName = w[2];
            t.ReceiveTimeout = 0;
            Set(LinkState.Connected, "Conectado a " + HostName);

            while (!stop && Wire.Read(ns, out type, out payload))
            {
                if (FrameType.IsShare(type))
                {
                    if (payload.Length >= 2)
                    {
                        var rest = new byte[payload.Length - 2];
                        Buffer.BlockCopy(payload, 2, rest, 0, rest.Length);
                        var sh = ShareFrame; if (sh != null) sh(type, payload[1], rest);
                    }
                    continue;
                }
                switch (type)
                {
                    case FrameType.Input:
                        InputMessage m;
                        if (InputMessage.TryRead(payload, out m)) Injector.Inject(m);
                        break;
                    case FrameType.Layout:
                        var h = LayoutReceived; if (h != null) h(Encoding.UTF8.GetString(payload));
                        break;
                    case FrameType.Active:
                        var a = ActiveChanged; if (a != null) a(payload.Length > 0 && payload[0] == (byte)'1');
                        break;
                }
            }
            return true;
        }
        catch (Exception ex) { lastFail = ex.GetType().Name; Log.C("sessão caiu: " + ex.GetType().Name + " " + ex.Message); return false; }
        finally
        {
            Log.C("sessão encerrada");
            lock (writeLock) stream = null;
            try { if (t != null) t.Close(); } catch { }
            var a2 = ActiveChanged; if (a2 != null) a2(false);
            var se = SessionEnded; if (se != null) se();
        }
    }
}
