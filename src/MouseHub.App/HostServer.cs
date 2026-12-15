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
    public event Action<ClientConn> Closed;
    readonly BlockingCollection<byte[]> queue = new BlockingCollection<byte[]>();

    internal void StartSender()
    {
        new Thread(() =>
        {
            try { foreach (var f in queue.GetConsumingEnumerable()) Stream.Write(f, 0, f.Length); }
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
    public event Action<ClientConn> Joined;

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
            try { t = listener.AcceptTcpClient(); } catch { break; }
            new Thread(() => Handle(t)) { IsBackground = true, Name = "client" }.Start();
        }
    }

    void DiscoveryLoop()
    {
        try
        {
            udp = new UdpClient();
            udp.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            udp.Client.Bind(new IPEndPoint(IPAddress.Any, NetUtil.UdpPort));
            while (running)
            {
                var ep = new IPEndPoint(IPAddress.Any, 0);
                var data = udp.Receive(ref ep);
                var s = Encoding.UTF8.GetString(data);
                if (s.StartsWith("MH2?") && string.Equals(s.Substring(4).Trim(), Code, StringComparison.OrdinalIgnoreCase))
                {
                    var reply = Encoding.UTF8.GetBytes("MH2!" + Port + "|" + HostName);
                    udp.Send(reply, reply.Length, ep);
                }
            }
        }
        catch { }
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
            t.NoDelay = true;
            NetUtil.KeepAlive(t.Client);
            t.ReceiveTimeout = 5000;
            var ns = t.GetStream();
            byte type; byte[] payload;
            if (!Wire.Read(ns, out type, out payload) || type != FrameType.Hello) { t.Close(); return; }
            var p = Encoding.UTF8.GetString(payload).Split('|');
            if (p.Length < 5 || p[0] != "MH2") { Reject(ns, t, "Versão incompatível do Mouse Hub."); return; }
            if (!string.Equals(p[1], Code, StringComparison.OrdinalIgnoreCase)) { Reject(ns, t, "Código da sessão incorreto."); return; }
            int w, h; int.TryParse(p[3], out w); int.TryParse(p[4], out h);

            c = new ClientConn { Tcp = t, Stream = ns, W = w, H = h, Address = ((IPEndPoint)t.Client.RemoteEndPoint).Address.ToString() };
            lock (gate)
            {
                var baseName = CleanName(p[2]); var name = baseName; int n = 2;
                while (clients.Any(x => string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase)) ||
                       string.Equals(HostName, name, StringComparison.OrdinalIgnoreCase)) name = baseName + " " + n++;
                c.Name = name;
                int id = 1; while (clients.Any(x => x.Id == id)) id++;
                if (id > 99) { Reject(ns, t, "Limite de máquinas atingido."); return; }
                c.Id = id;
                clients.Add(c);
            }
            t.ReceiveTimeout = 0;
            c.StartSender();
            c.Closed += x => { lock (gate) clients.Remove(x); var h2 = RosterChanged; if (h2 != null) h2(); };
            c.Send(Wire.BuildText(FrameType.Welcome, c.Id + "|" + HostName + "|" + c.Name));
            Log.W("cliente entrou: " + c.Name + " id=" + c.Id + " " + c.Address);
            var hj = Joined; if (hj != null) hj(c);
            var hr = RosterChanged; if (hr != null) hr();

            while (Wire.Read(ns, out type, out payload))
            {
                if (type == FrameType.Size)
                {
                    var q = Encoding.UTF8.GetString(payload).Split('|');
                    int nw, nh;
                    if (q.Length == 2 && int.TryParse(q[0], out nw) && int.TryParse(q[1], out nh)) { c.W = nw; c.H = nh; var h3 = RosterChanged; if (h3 != null) h3(); }
                }
            }
        }
        catch (Exception ex) { Log.W("cliente erro: " + ex.GetType().Name + " " + ex.Message); }
        finally
        {
            if (c != null) Log.W("cliente saiu: " + c.Name);
            if (c != null) c.Close(); else { try { t.Close(); } catch { } }
        }
    }
}
