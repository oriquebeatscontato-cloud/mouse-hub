using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace MouseHub;

static class NetUtil
{
    public const int UdpPort = 47900;
    public static volatile string OtherHost = "";   // um principal respondeu, mas com código diferente: "ip|nome"
    public static readonly int FirstTcpPort = int.TryParse(Environment.GetEnvironmentVariable("MOUSEHUB_PORT"), out var pb) ? pb : 47901;   // MOUSEHUB_PORT: só para testes
    public static readonly int LastTcpPort = FirstTcpPort + 9;

    public static string NewCode()
    {
        var forced = Environment.GetEnvironmentVariable("MOUSEHUB_CODE"); // só para testes
        if (!string.IsNullOrEmpty(forced)) return forced.ToUpperInvariant();
        const string alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789"; // 32 símbolos, sem 0/O/1/I
        var b = new byte[6];
        using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(b);
        var sb = new StringBuilder();
        foreach (var x in b) sb.Append(alphabet[x % 32]);
        return sb.ToString();
    }

    /// <summary>Detecta conexões mortas em ~10 s (Wi-Fi caiu, notebook dormiu).</summary>
    public static void KeepAlive(Socket s)
    {
        try
        {
            s.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive, true);
            var b = new byte[12];
            BitConverter.GetBytes(1).CopyTo(b, 0);
            BitConverter.GetBytes(5000).CopyTo(b, 4);
            BitConverter.GetBytes(2000).CopyTo(b, 8);
            s.IOControl(IOControlCode.KeepAliveValues, b, null);
        }
        catch { }
    }

    public static List<IPAddress> LocalAddresses()
    {
        var list = new List<IPAddress>();
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up) continue;
                if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback || ni.NetworkInterfaceType == NetworkInterfaceType.Tunnel) continue;
                var props = ni.GetIPProperties();
                if (props.GatewayAddresses.Count == 0) continue; // ignora adaptadores virtuais sem rota
                foreach (var ua in props.UnicastAddresses)
                    if (ua.Address.AddressFamily == AddressFamily.InterNetwork) list.Add(ua.Address);
            }
        }
        catch { }
        return list;
    }

    static IEnumerable<IPAddress> BroadcastTargets()
    {
        yield return IPAddress.Broadcast;
        yield return IPAddress.Loopback; // outra instância na mesma máquina
        List<UnicastIPAddressInformation> infos = new List<UnicastIPAddressInformation>();
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
                if (ni.OperationalStatus == OperationalStatus.Up && ni.NetworkInterfaceType != NetworkInterfaceType.Loopback)
                    foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                        if (ua.Address.AddressFamily == AddressFamily.InterNetwork && ua.IPv4Mask != null) infos.Add(ua);
        }
        catch { }
        foreach (var ua in infos)
        {
            var a = ua.Address.GetAddressBytes(); var m = ua.IPv4Mask.GetAddressBytes();
            var bc = new byte[4];
            for (int i = 0; i < 4; i++) bc[i] = (byte)(a[i] | ~m[i]);
            yield return new IPAddress(bc);
        }
    }

    /// <summary>Todos os endereços das redes locais (até 1022 por rede): o broadcast pode ser filtrado pelo roteador ou sair pelo adaptador errado; o envio direto não.</summary>
    static IEnumerable<IPAddress> SweepOf(Nic n)
    {
        if (n.Vpn) yield break;                       // não varre redes de VPN corporativa
        var a = n.Addr.GetAddressBytes(); var m = n.Mask.GetAddressBytes();
        uint ip = (uint)(a[0] << 24 | a[1] << 16 | a[2] << 8 | a[3]), mask = (uint)(m[0] << 24 | m[1] << 16 | m[2] << 8 | m[3]);
        uint net = ip & mask, bc = net | ~mask;
        if (bc - net < 2 || bc - net > 1022) yield break;
        for (uint x = net + 1; x < bc; x++)
            if (x != ip) yield return new IPAddress(new[] { (byte)(x >> 24), (byte)(x >> 16), (byte)(x >> 8), (byte)x });
    }

    /// <summary>Uma interface de rede IPv4 ativa. Vpn = parece adaptador de VPN/virtual (tratado por último e nunca varrido).</summary>
    public sealed class Nic
    {
        public int Index; public string Name = "", Desc = ""; public IPAddress Addr, Mask; public bool Vpn;
        public bool Contains(IPAddress x)
        {
            var a = Addr.GetAddressBytes(); var m = Mask.GetAddressBytes(); var b = x.GetAddressBytes();
            for (int i = 0; i < 4; i++) if ((a[i] & m[i]) != (b[i] & m[i])) return false;
            return true;
        }
        public IPAddress Broadcast
        {
            get { var a = Addr.GetAddressBytes(); var m = Mask.GetAddressBytes(); var r = new byte[4]; for (int i = 0; i < 4; i++) r[i] = (byte)(a[i] | ~m[i]); return new IPAddress(r); }
        }
    }

    static readonly Regex VpnRx = new Regex("vpn|tap-|tap windows|wintun|anyconnect|forti|check ?point|svpn|wan miniport|virtual|vmware|vbox|hyper-v|vethernet|wsl|zerotier|tailscale|cisco|palo ?alto|globalprotect|juniper|pulse|wireguard|nord|bluetooth", RegexOptions.IgnoreCase);

    public static List<Nic> Nics()
    {
        var l = new List<Nic>();
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up || ni.NetworkInterfaceType == NetworkInterfaceType.Loopback || ni.NetworkInterfaceType == NetworkInterfaceType.Tunnel) continue;
                var props = ni.GetIPProperties();
                IPv4InterfaceProperties v4 = null; try { v4 = props.GetIPv4Properties(); } catch { }
                if (v4 == null) continue;
                foreach (var ua in props.UnicastAddresses)
                    if (ua.Address.AddressFamily == AddressFamily.InterNetwork && ua.IPv4Mask != null && !ua.Address.ToString().StartsWith("169.254."))
                        l.Add(new Nic { Index = v4.Index, Name = ni.Name, Desc = ni.Description, Addr = ua.Address, Mask = ua.IPv4Mask, Vpn = ni.NetworkInterfaceType == NetworkInterfaceType.Ppp || VpnRx.IsMatch(ni.Name + " " + ni.Description) });
            }
        }
        catch { }
        return l.OrderBy(x => x.Vpn).ToList();
    }

    /// <summary>Força o socket a sair por esta interface (ignora a rota padrão, que com VPN pode apontar para o túnel).</summary>
    static void Pin(Socket s, Nic n)
    {
        try { s.SetSocketOption(SocketOptionLevel.IP, (SocketOptionName)31, IPAddress.HostToNetworkOrder(n.Index)); } catch { }   // IP_UNICAST_IF
        s.Bind(new IPEndPoint(n.Addr, 0));
    }

    public static string NetworksText()
    {
        var l = new List<string>();
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up || ni.NetworkInterfaceType == NetworkInterfaceType.Loopback || ni.NetworkInterfaceType == NetworkInterfaceType.Tunnel) continue;
            }
        }
        catch { }
        foreach (var n in Nics()) l.Add(n.Addr + " (" + n.Name + (n.Vpn ? ", VPN" : "") + ")");
        return l.Count == 0 ? "nenhuma rede ativa" : string.Join(", ", l);
    }

    [System.Runtime.InteropServices.DllImport("iphlpapi.dll")] static extern int GetBestInterface(uint dest, out int index);

    static bool TryTcp(IPEndPoint ep, Nic nic, int timeoutMs, out int ms)
    {
        ms = 0; var sw = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            using (var s = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp))
            {
                if (nic != null) Pin(s, nic);
                var ar = s.BeginConnect(ep, null, null);
                if (!ar.AsyncWaitHandle.WaitOne(timeoutMs)) return false;
                s.EndConnect(ar); ms = (int)sw.ElapsedMilliseconds; return true;
            }
        }
        catch { return false; }
    }

    static int Prefix(IPAddress m) { int n = 0; foreach (var b in m.GetAddressBytes()) for (int i = 7; i >= 0; i--) if ((b & (1 << i)) != 0) n++; return n; }

    /// <summary>Relatório de rede para entender por que não conecta (interfaces, busca pelo código, rota até o principal, teste TCP por caminho, fim do log).</summary>
    public static void Diagnose(string code, string ip, string lastHost, Action<string> say)
    {
        say("Mouse Hub v" + Updater.CurrentText + "   " + DateTime.Now.ToString("dd/MM/yyyy HH:mm:ss") + "   máquina: " + Environment.MachineName);
        var nics = Nics();
        say("\r\nINTERFACES DE REDE ATIVAS");
        if (nics.Count == 0) say("  nenhuma");
        foreach (var n in nics) say("  " + n.Name + (n.Vpn ? "  [VPN/virtual]" : "") + "  " + n.Addr + "/" + Prefix(n.Mask) + "  - " + n.Desc);

        IPAddress target = null; IPAddress t2; int dport = 0;
        if (code != null && code.Length == 6)
        {
            say("\r\nBUSCA PELO CÓDIGO " + code.ToUpperInvariant() + " (4 s)...");
            IPAddress via; IPAddress hint = null; IPAddress.TryParse(lastHost ?? "", out hint);
            var ep = Discover(code, 4000, () => false, hint, out via);
            if (ep != null) { target = ep.Address; dport = ep.Port; say("  OK: o principal respondeu em " + ep + " pela " + (via == null ? "rota padrão" : "interface " + via)); }
            else
            {
                say("  Sem resposta do principal.");
                if (!string.IsNullOrEmpty(OtherHost)) say("  Mas um principal respondeu com OUTRO código: " + OtherHost.Replace("|", " / ") + " - digite o código que aparece nele agora.");
                else say("  Nenhum principal respondeu: o pedido não chegou, ou a resposta não voltou (VPN, firewall ou rede diferente?).");
            }
        }
        if (target == null && IPAddress.TryParse((ip ?? "").Trim(), out t2)) target = t2;
        if (target == null && IPAddress.TryParse((lastHost ?? "").Trim(), out t2)) target = t2;
        if (target == null) { say("\r\nSem endereço do principal para testar (digite o código certo, ou use Avançado e informe o IP)."); }
        else
        {
            say("\r\nROTA ATÉ O PRINCIPAL " + target);
            try
            {
                int idx; int r = GetBestInterface(BitConverter.ToUInt32(target.GetAddressBytes(), 0), out idx);
                var best = nics.FirstOrDefault(n => n.Index == idx);
                say("  O Windows escolhe sair por: " + (r != 0 ? "(não foi possível descobrir)" : best != null ? best.Name + (best.Vpn ? "  [VPN/virtual] <-- suspeito: o tráfego local pode estar indo para o túnel" : "") : "interface #" + idx));
            }
            catch { say("  (não foi possível descobrir a rota)"); }
            var ports = new List<int>(); if (dport > 0) ports.Add(dport);
            for (int q = 47901; q <= 47905; q++) if (!ports.Contains(q)) ports.Add(q);
            say("\r\nTESTE DE CONEXÃO TCP (portas " + string.Join(", ", ports) + ")");
            var paths = new List<Nic> { null };
            foreach (var n in nics) if (n.Contains(target)) paths.Add(n);
            bool any = false;
            foreach (var pth in paths)
            {
                string name = pth == null ? "rota padrão" : pth.Name + (pth.Vpn ? " [VPN]" : "");
                string res = "";
                foreach (var port in ports)
                {
                    int ms;
                    if (TryTcp(new IPEndPoint(target, port), pth, 700, out ms)) { res += " " + port + ":OK(" + ms + "ms)"; any = true; }
                }
                say("  por " + name + ": " + (res.Length == 0 ? "nenhuma porta respondeu" : res.Trim()));
            }
            say(any ? "  => Há caminho até o principal." : "  => NENHUM caminho respondeu: bloqueio de firewall/VPN, ou o principal não está aberto/na mesma rede.");
        }

        say("\r\nFIM DO LOG LOCAL");
        try
        {
            var f = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MouseHub", "mousehub.log");
            string[] lines;
            using (var fs = new System.IO.FileStream(f, System.IO.FileMode.Open, System.IO.FileAccess.Read, System.IO.FileShare.ReadWrite))
            using (var rd = new System.IO.StreamReader(fs, Encoding.UTF8)) lines = rd.ReadToEnd().Split('\n');
            foreach (var l in lines.Skip(Math.Max(0, lines.Length - 25))) if (l.Trim().Length > 0) say("  " + l.TrimEnd());
        }
        catch { say("  (sem log ainda)"); }
    }

    static Socket NewUdp(Nic n)
    {
        try
        {
            var u = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            u.EnableBroadcast = true;
            try { u.IOControl(-1744830452, new byte[] { 0, 0, 0, 0 }, null); } catch { }
            if (n != null) Pin(u, n); else u.Bind(new IPEndPoint(IPAddress.Any, 0));
            return u;
        }
        catch { return null; }
    }

    /// <summary>Procura o host com este código, mandando o pedido por CADA interface (com VPN o caminho padrão pode ser o errado). via = endereço local da interface que recebeu a resposta (null = rota padrão).</summary>
    public static IPEndPoint Discover(string code, int timeoutMs, Func<bool> cancelled, IPAddress hint, out IPAddress via)
    {
        via = null; OtherHost = "";
        var req = Encoding.UTF8.GetBytes("MH2?" + code.ToUpperInvariant());
        var nics = Nics();
        var socks = new List<KeyValuePair<Socket, Nic>>();
        var def = NewUdp(null); if (def != null) socks.Add(new KeyValuePair<Socket, Nic>(def, null));
        foreach (var n in nics) { var u = NewUdp(n); if (u != null) socks.Add(new KeyValuePair<Socket, Nic>(u, n)); }
        var defTargets = BroadcastTargets().ToList();
        if (hint != null) defTargets.Insert(0, hint);
        defTargets = defTargets.Distinct().ToList();
        var buf = new byte[512];
        int round = 0; var end = Environment.TickCount + timeoutMs;
        try
        {
            while (Environment.TickCount - end < 0 && !cancelled())
            {
                bool sweepNow = round++ % 2 == 0;
                foreach (var kv in socks)
                {
                    var targets = kv.Value == null ? defTargets : new List<IPAddress> { IPAddress.Broadcast, kv.Value.Broadcast };
                    if (kv.Value != null && hint != null) targets.Add(hint);
                    foreach (var t in targets) try { kv.Key.SendTo(req, new IPEndPoint(t, UdpPort)); } catch { }
                    if (sweepNow && kv.Value != null)
                        foreach (var t in SweepOf(kv.Value)) try { kv.Key.SendTo(req, new IPEndPoint(t, UdpPort)); } catch { }
                }
                var ready = socks.Select(k => k.Key).ToList();
                try { Socket.Select(ready, null, null, 400000); } catch { Thread.Sleep(200); continue; }
                foreach (var r in ready)
                {
                    EndPoint from = new IPEndPoint(IPAddress.Any, 0); int len;
                    try { len = r.ReceiveFrom(buf, ref from); } catch (SocketException) { continue; }
                    var ep = (IPEndPoint)from; var s = Encoding.UTF8.GetString(buf, 0, len);
                    if (s.StartsWith("MH2~"))
                    {
                        var parts = s.Substring(4).Split('|');
                        OtherHost = ep.Address + "|" + (parts.Length > 1 ? parts[1] : "");
                    }
                    else if (s.StartsWith("MH2!"))
                    {
                        int port;
                        if (int.TryParse(s.Substring(4).Split('|')[0], out port))
                        {
                            var nic = socks.First(k => k.Key == r).Value;
                            via = nic == null ? null : nic.Addr;
                            Log.C("host respondeu em " + ep.Address + ":" + port + " pela " + (nic == null ? "rota padrão" : nic.Name + " " + nic.Addr));
                            return new IPEndPoint(ep.Address, port);
                        }
                    }
                }
            }
        }
        finally { foreach (var kv in socks) try { kv.Key.Close(); } catch { } }
        return null;
    }

    /// <summary>Conecta ao host tentando ao mesmo tempo a rota padrão e as interfaces físicas da mesma rede; vence a primeira que conectar.</summary>
    public static TcpClient ConnectRace(IPEndPoint ep, IPAddress via, int timeoutMs, out string how)
    {
        var attempts = new List<Nic> { null };
        if (!IPAddress.IsLoopback(ep.Address))
        {
            var nics = Nics();
            if (via != null) { var v = nics.FirstOrDefault(n => n.Addr.Equals(via)); if (v != null) attempts.Add(v); }
            foreach (var n in nics) if (!n.Vpn && n.Contains(ep.Address) && !attempts.Contains(n)) attempts.Add(n);
        }
        var lk = new object(); TcpClient winner = null; string winHow = ""; bool finished = false; int pending = attempts.Count;
        var done = new ManualResetEvent(false);
        foreach (var a in attempts)
        {
            var nic = a;
            new Thread(() =>
            {
                Socket s = null; bool ok = false;
                try
                {
                    s = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
                    if (nic != null) Pin(s, nic);
                    var ar = s.BeginConnect(ep, null, null);
                    if (ar.AsyncWaitHandle.WaitOne(timeoutMs)) { s.EndConnect(ar); ok = true; }
                }
                catch { }
                lock (lk)
                {
                    if (ok && winner == null && !finished) { winner = new TcpClient(AddressFamily.InterNetwork); winner.Client = s; winHow = nic == null ? "rota padrão" : nic.Name + " " + nic.Addr; s = null; done.Set(); }
                    if (--pending == 0) done.Set();
                }
                if (s != null) try { s.Close(); } catch { }
            }) { IsBackground = true, Name = "connect" }.Start();
        }
        done.WaitOne(timeoutMs + 700);
        lock (lk) { finished = true; how = winHow; return winner; }
    }
}
