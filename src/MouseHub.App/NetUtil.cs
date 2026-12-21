using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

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
    static List<IPAddress> SweepTargets()
    {
        var list = new List<IPAddress>();
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up || ni.NetworkInterfaceType == NetworkInterfaceType.Loopback || ni.NetworkInterfaceType == NetworkInterfaceType.Tunnel) continue;
                foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                {
                    if (ua.Address.AddressFamily != AddressFamily.InterNetwork || ua.IPv4Mask == null) continue;
                    var a = ua.Address.GetAddressBytes(); var m = ua.IPv4Mask.GetAddressBytes();
                    uint ip = (uint)(a[0] << 24 | a[1] << 16 | a[2] << 8 | a[3]), mask = (uint)(m[0] << 24 | m[1] << 16 | m[2] << 8 | m[3]);
                    uint net = ip & mask, bc = net | ~mask;
                    if (bc - net < 2 || bc - net > 1022) continue;
                    for (uint x = net + 1; x < bc && list.Count < 2048; x++)
                        if (x != ip) list.Add(new IPAddress(new[] { (byte)(x >> 24), (byte)(x >> 16), (byte)(x >> 8), (byte)x }));
                }
            }
        }
        catch { }
        return list.Distinct().ToList();
    }

    public static string NetworksText()
    {
        var l = new List<string>();
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up || ni.NetworkInterfaceType == NetworkInterfaceType.Loopback || ni.NetworkInterfaceType == NetworkInterfaceType.Tunnel) continue;
                foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                    if (ua.Address.AddressFamily == AddressFamily.InterNetwork) l.Add(ua.Address + " (" + ni.Name + ")");
            }
        }
        catch { }
        return l.Count == 0 ? "nenhuma rede ativa" : string.Join(", ", l);
    }

    /// <summary>Procura na rede local o host que tem este código de sessão.</summary>
    public static IPEndPoint Discover(string code, int timeoutMs, Func<bool> cancelled, IPAddress hint = null)
    {
        var req = Encoding.UTF8.GetBytes("MH2?" + code.ToUpperInvariant());
        var targets = BroadcastTargets().ToList();
        if (hint != null) targets.Insert(0, hint);
        targets = targets.Distinct().ToList();
        var sweep = SweepTargets();
        int round = 0;
        OtherHost = "";
        var end = Environment.TickCount + timeoutMs;
        using (var udp = new UdpClient())
        {
            udp.EnableBroadcast = true;
            udp.Client.ReceiveTimeout = 400;
            try { udp.Client.IOControl(-1744830452, new byte[] { 0, 0, 0, 0 }, null); } catch { }
            while (Environment.TickCount - end < 0 && !cancelled())
            {
                foreach (var t in targets)
                    try { udp.Send(req, req.Length, new IPEndPoint(t, UdpPort)); } catch { }
                if (round++ % 2 == 0)
                    foreach (var t in sweep)
                        try { udp.Send(req, req.Length, new IPEndPoint(t, UdpPort)); } catch { }
                try
                {
                    var ep = new IPEndPoint(IPAddress.Any, 0);
                    var data = udp.Receive(ref ep);
                    var s = Encoding.UTF8.GetString(data);
                    if (s.StartsWith("MH2~"))
                    {
                        var parts = s.Substring(4).Split('|');
                        OtherHost = ep.Address + "|" + (parts.Length > 1 ? parts[1] : "");
                    }
                    else if (s.StartsWith("MH2!"))
                    {
                        int port;
                        if (int.TryParse(s.Substring(4).Split('|')[0], out port)) return new IPEndPoint(ep.Address, port);
                    }
                }
                catch (SocketException) { }
            }
        }
        return null;
    }
}
