using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace MouseHub;

sealed class ClientConn
{
    public int Id;
    public string Name;
    public int W, H;
    public string Address;
    internal TcpClient Tcp;
    internal System.Net.Sockets.NetworkStream Stream;
    public volatile bool Alive = true;
    public readonly DateTime Created = DateTime.UtcNow;
    public event Action<ClientConn> Closed;
    readonly BlockingCollection<byte[]> queue = new BlockingCollection<byte[]>();
    public readonly AutoResetEvent Drained = new AutoResetEvent(false);
    public int Pending { get { try { return queue.Count; } catch { return 0; } } }

    internal void StartSender()
    {
        new Thread(() =>
        {
            try { foreach (var f in queue.GetConsumingEnumerable()) { Stream.Write(f, 0, f.Length); Drained.Set(); } }
            catch { }
            Close();
        }) { IsBackground = true, Name = "send-" + Id }.Start();
    }

    public void Send(byte[] frame)
    {
        if (!Alive) return;
        try { queue.Add(frame); } catch { }
    }

    public void Close()
    {
        if (!Alive) return;
        Alive = false;
        try { queue.CompleteAdding(); } catch { }
        try { Tcp.Close(); } catch { }
        var h = Closed; if (h != null) h(this);
    }
}

/// <summary>Servidor da sessão: roda dentro do próprio app do host (sem relay externo).</summary>
sealed class HostServer
{
    public string Code { get; private set; }
    public int Port { get; private set; }
    public string HostName = Environment.MachineName;
    public event Action RosterChanged;
    public event Action<string> Notice;      // avisos para a tela do principal (ex.: alguém procurou com o código errado)
    readonly Dictionary<string, int> heard = new Dictionary<string, int>();
    public event Action<ClientConn> Joined;
    public event Action<ClientConn> Left;
    public event Action<byte, int, byte[]> ShareFrame;
    public event Action<int, string> SinkChanged;       // saída principal de áudio mudou (id, nome; id -1 = nenhuma; 0 = o próprio host)
    public int SinkId = -1;
    public string SinkName = "";

    /// <summary>Define quem toca o áudio das outras máquinas (0 = host, -1 = ninguém) e avisa todo mundo.</summary>
    public void SetSink(int id)
    {
        var c = id > 0 ? Get(id) : null;
        if (id > 0 && c == null) id = -1;
        SinkId = id; SinkName = id == 0 ? HostName : (c != null ? c.Name : "");
        foreach (var x in Snapshot()) SendSinkTo(x);
        var h = SinkChanged; if (h != null) h(SinkId, SinkName);
    }

    void SendSinkTo(ClientConn c)
    {
        var msg = Encoding.UTF8.GetBytes("sink|" + SinkId + "|" + SinkName);
        var body = new byte[2 + msg.Length]; body[0] = (byte)c.Id; body[1] = (byte)ShareService.SystemSrc;
        Buffer.BlockCopy(msg, 0, body, 2, msg.Length);
        c.Send(Wire.Build(FrameType.AudioCtl, body));
    }   // (tipo, id de origem, corpo) dirigido ao próprio host

    /// <summary>Envia um quadro de compartilhamento do host para um cliente.</summary>
    public bool SendShare(int dst, byte type, byte[] rest)
    {
        var c = Get(dst);
        if (c == null || !c.Alive) return false;
        if (type == FrameType.Video && c.Pending > 30) return true;      // imagem atrasada: descarta, sem travar o mouse
        var body = new byte[2 + rest.Length];
        body[0] = (byte)dst; body[1] = 0;
        Buffer.BlockCopy(rest, 0, body, 2, rest.Length);
        c.Send(Wire.Build(type, body));
        return true;
    }

    /// <summary>Espera a fila do cliente esvaziar um pouco (para arquivos não travarem o mouse).</summary>
    public bool Throttle(int dst, int maxPending)
    {
        var c = Get(dst);
        while (c != null && c.Alive && c.Pending > maxPending) c.Drained.WaitOne(100);
        return c != null && c.Alive;
    }

    void Route(ClientConn from, byte type, byte[] payload)
    {
        int dst = payload[0]; payload[1] = (byte)from.Id;     // a origem é sempre carimbada aqui
        if (type == FrameType.AudioCtl && dst == 0)
        {
            var ctl = Encoding.UTF8.GetString(payload, 2, payload.Length - 2);
            if (ctl == "sink|on") SetSink(from.Id);
            else if (ctl == "sink|off" && SinkId == from.Id) SetSink(-1);
            return;
        }
        if (type == FrameType.Audio && dst == FrameType.AudioDst)
        {
            int sid = SinkId;
            if (sid == 0)
            {
                var pcm = new byte[payload.Length - 2]; Buffer.BlockCopy(payload, 2, pcm, 0, pcm.Length);
                var ha = ShareFrame; if (ha != null) ha(type, from.Id, pcm);
            }
            else if (sid > 0 && sid != from.Id)
            {
                var st = Get(sid);
                payload[0] = (byte)sid;
                if (st != null && st.Alive && st.Pending <= 40) st.Send(Wire.Build(type, payload));   // atrasado demais? descarta, sem travar quem envia
            }
            return;
        }
        if (dst == 0)
        {
            var rest = new byte[payload.Length - 2];
            Buffer.BlockCopy(payload, 2, rest, 0, rest.Length);
            var h = ShareFrame; if (h != null) h(type, from.Id, rest);
            return;
        }
        var t = Get(dst);
        if (t == null || !t.Alive)
        {
            if (type != FrameType.Note)
            {
                var msg = Encoding.UTF8.GetBytes("a máquina de destino não está mais conectada.");
                var body = new byte[2 + msg.Length]; body[0] = (byte)from.Id; body[1] = (byte)ShareService.SystemSrc;
                Buffer.BlockCopy(msg, 0, body, 2, msg.Length);
                from.Send(Wire.Build(FrameType.Note, body));
            }
            return;
        }
        if (type == FrameType.Video) { if (t.Pending <= 30) t.Send(Wire.Build(type, payload)); return; }
        t.Send(Wire.Build(type, payload));
        while (t.Alive && t.Pending > 12) t.Drained.WaitOne(100);   // contrapressão: segura quem envia
    }

    readonly object gate = new object();
    readonly List<ClientConn> clients = new List<ClientConn>();
    TcpListener listener;
    UdpClient udp;
    volatile bool running;

    public void Start()
    {
        Code = NetUtil.NewCode();
        for (int p = NetUtil.FirstTcpPort; p <= NetUtil.LastTcpPort && listener == null; p++)
        {
            try { var l = new TcpListener(IPAddress.Any, p); l.Start(); listener = l; Port = p; }
            catch (SocketException) { }
        }
        if (listener == null) throw new InvalidOperationException("Nenhuma porta livre entre 47901 e 47910.");
        running = true;
        Log.C("host iniciado: código " + Code + ", porta " + Port + ", redes: " + NetUtil.NetworksText());
        new Thread(AcceptLoop) { IsBackground = true, Name = "accept" }.Start();
        new Thread(DiscoveryLoop) { IsBackground = true, Name = "discovery" }.Start();
    }

    public void Stop()
    {
        running = false;
        try { listener.Stop(); } catch { }
        try { if (udp != null) udp.Close(); } catch { }
        foreach (var c in Snapshot()) c.Close();
    }

    public ClientConn[] Snapshot() { lock (gate) return clients.ToArray(); }
    public ClientConn Get(int id) { lock (gate) return clients.FirstOrDefault(c => c.Id == id); }
    public ClientConn Find(string name)
    {
        lock (gate) return clients.FirstOrDefault(c => c.W > 0 && string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase));
    }

    void AcceptLoop()
    {
        while (running)
        {
            TcpClient t;
            try { t = listener.AcceptTcpClient(); }
            catch (Exception ex)
            {
                if (!running) break;                    // encerrando de propósito
                Log.C("aceite falhou (continua): " + ex.GetType().Name + " " + ex.Message);
                Thread.Sleep(200); continue;            // erro passageiro não pode parar o aceite para sempre
            }
            new Thread(() => Handle(t)) { IsBackground = true, Name = "client" }.Start();
        }
    }

    UdpClient OpenUdp()
    {
        var u = new UdpClient();
        u.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
        // O Windows avisa "conexão cancelada" quando um cliente fecha o socket antes de ler a 2ª resposta;
        // sem desligar isso, esse aviso derrubava a descoberta do host para sempre.
        try { u.Client.IOControl(-1744830452, new byte[] { 0, 0, 0, 0 }, null); } catch { }
        u.Client.Bind(new IPEndPoint(IPAddress.Any, NetUtil.UdpPort));
        return u;
    }

    void DiscoveryLoop()
    {
        while (running)
        {
            try
            {
                if (udp == null) udp = OpenUdp();
                var ep = new IPEndPoint(IPAddress.Any, 0);
                var data = udp.Receive(ref ep);
                var s = Encoding.UTF8.GetString(data);
                if (s.StartsWith("MH2?"))
                {
                    var asked = s.Substring(4).Trim();
                    if (string.Equals(asked, Code, StringComparison.OrdinalIgnoreCase))
                    {
                        var reply = Encoding.UTF8.GetBytes("MH2!" + Port + "|" + HostName);
                        udp.Send(reply, reply.Length, ep);
                    }
                    else
                    {
                        // Alguém na rede procurou outro código: avisa quem procurou (sem revelar o código) e o principal.
                        var reply = Encoding.UTF8.GetBytes("MH2~" + Port + "|" + HostName);
                        udp.Send(reply, reply.Length, ep);
                        var key = ep.Address + "/" + asked; int now = Environment.TickCount;
                        int last; bool fresh;
                        lock (heard) { fresh = !heard.TryGetValue(key, out last) || unchecked(now - last) > 60000; if (fresh) heard[key] = now; }
                        if (fresh)
                        {
                            var msg = ep.Address + " procurou a sessão “" + asked + "”, mas o código atual é outro.";
                            Log.C("descoberta: " + msg);
                            var nh = Notice; if (nh != null) nh(msg);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                if (!running) return;
                Log.C("descoberta: " + ex.GetType().Name + " " + ex.Message + " (continua)");
                if (!(ex is SocketException) || ((SocketException)ex).SocketErrorCode != SocketError.ConnectionReset)
                {
                    try { if (udp != null) udp.Close(); } catch { }
                    udp = null;                         // reabre o socket na próxima volta
                    Thread.Sleep(1000);
                }
            }
        }
    }

    static string CleanName(string s)
    {
        var sb = new StringBuilder();
        foreach (var ch in s ?? "")
            if (char.IsLetterOrDigit(ch) || ch == '-' || ch == '_' || ch == ' ' || ch == '.') sb.Append(ch);
        var n = sb.ToString().Trim();
        if (n.Length > 24) n = n.Substring(0, 24).Trim();
        return n.Length == 0 ? "Maquina" : n;
    }

    void Reject(System.Net.Sockets.NetworkStream ns, TcpClient t, string msg)
    {
        try { var f = Wire.BuildText(FrameType.Error, msg); ns.Write(f, 0, f.Length); } catch { }
        try { t.Close(); } catch { }
    }

    void Handle(TcpClient t)
    {
        ClientConn c = null;
        try
        {
            Log.C("conexão TCP chegou de " + t.Client.RemoteEndPoint);
            t.NoDelay = true;
            NetUtil.KeepAlive(t.Client);
            t.ReceiveTimeout = 5000;
            var ns = t.GetStream();
            byte type; byte[] payload;
            if (!Wire.Read(ns, out type, out payload) || type != FrameType.Hello) { Log.C("conexão descartada (sonda ou tentativa paralela, sem Hello) de " + t.Client.RemoteEndPoint); t.Close(); return; }
            var p = Encoding.UTF8.GetString(payload).Split('|');
            if (p.Length < 5 || p[0] != "MH2") { Log.C("recusado: versão incompatível de " + t.Client.RemoteEndPoint); Reject(ns, t, "Versão incompatível do Mouse Hub."); return; }
            if (!string.Equals(p[1], Code, StringComparison.OrdinalIgnoreCase))
            {
                var m2 = t.Client.RemoteEndPoint + " tentou entrar com o código “" + p[1] + "”, mas o código atual é outro.";
                Log.C("recusado: " + m2); var nh2 = Notice; if (nh2 != null) nh2(m2);
                Reject(ns, t, "Código da sessão incorreto. O código atual aparece no principal."); return;
            }
            int w, h; int.TryParse(p[3], out w); int.TryParse(p[4], out h);

            c = new ClientConn { Tcp = t, Stream = ns, W = w, H = h, Address = ((IPEndPoint)t.Client.RemoteEndPoint).Address.ToString() };
            // Se o mesmo computador (mesmo nome e IP) voltou, a conexão antiga é um fantasma (queda sem aviso): troca por esta,
            // mantendo o nome e o lugar no mapa em vez de virar "nome 2".
            ClientConn ghost; var wanted = CleanName(p[2]);
            lock (gate) ghost = clients.FirstOrDefault(x => string.Equals(x.Name, wanted, StringComparison.OrdinalIgnoreCase) && x.Address == c.Address && (DateTime.UtcNow - x.Created).TotalSeconds > 5);   // recém-chegada não é fantasma (evita briga entre duas cópias)
            if (ghost != null) { Log.C("substituindo conexão antiga de " + ghost.Name); ghost.Close(); }
            lock (gate)
            {
                var baseName = CleanName(p[2]); var name = baseName; int n = 2;
                while (clients.Any(x => string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase)) ||
                       string.Equals(HostName, name, StringComparison.OrdinalIgnoreCase)) name = baseName + " " + n++;
                c.Name = name;
                int id = 1; while (clients.Any(x => x.Id == id)) id++;
                if (id > 99) { Reject(ns, t, "Limite de máquinas atingido."); return; }
                c.Id = id;
                // O Welcome tem que ser o PRIMEIRO quadro da fila, antes de o cliente entrar na lista: senão um Layout
                // enviado a todos nesse instante chega antes e o cliente recusa a conexão.
                c.Send(Wire.BuildText(FrameType.Welcome, c.Id + "|" + HostName + "|" + c.Name));
                clients.Add(c);
            }
            t.ReceiveTimeout = 0;
            c.StartSender();
            c.Closed += x => { lock (gate) clients.Remove(x); var hl = Left; if (hl != null) hl(x); if (SinkId == x.Id) SetSink(-1); var h2 = RosterChanged; if (h2 != null) h2(); };
            Log.C("cliente entrou: " + c.Name + " id=" + c.Id + " " + c.Address);
            if (SinkId >= 0) SendSinkTo(c);
            var hj = Joined; if (hj != null) hj(c);
            var hr = RosterChanged; if (hr != null) hr();

            while (Wire.Read(ns, out type, out payload))
            {
                if (FrameType.IsShare(type)) { if (payload.Length >= 2) Route(c, type, payload); continue; }
                if (type == FrameType.Size)
                {
                    var q = Encoding.UTF8.GetString(payload).Split('|');
                    int nw, nh;
                    if (q.Length == 2 && int.TryParse(q[0], out nw) && int.TryParse(q[1], out nh)) { c.W = nw; c.H = nh; var h3 = RosterChanged; if (h3 != null) h3(); }
                }
            }
        }
        catch (Exception ex) { Log.C("cliente erro: " + ex.GetType().Name + " " + ex.Message); }
        finally
        {
            if (c != null) Log.C("cliente saiu: " + c.Name);
            if (c != null) c.Close(); else { try { t.Close(); } catch { } }
        }
    }
}
