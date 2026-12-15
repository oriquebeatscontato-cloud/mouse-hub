using MouseHub.Agent;

var server = Environment.GetEnvironmentVariable("MOUSEHUB_SERVER") ?? "ws://localhost:5080";
var a = args.ToList();

string? Take(string flag)
{
    int i = a.IndexOf(flag);
    if (i < 0 || i + 1 >= a.Count) return null;
    var v = a[i + 1];
    a.RemoveRange(i, 2);
    return v;
}

server = Take("--server") ?? server;
var layout = Take("--layout");
var name = Take("--name") ?? Environment.MachineName;
var links = new List<string>();
for (string? l; (l = Take("--link")) is not null;) links.Add(l);

if (a.Count >= 1 && a[0] == "host") await Host.Run(server, links.ToArray(), layout);
else if (a.Count >= 2 && a[0] == "join") await Client.Run(server, a[1], name);
else Console.WriteLine(@"Uso:
  mousehub host [--layout NOME] [--link no.borda=no]... [--server ws://host:5080]
  mousehub join CODIGO [--name NOME] [--server ws://host:5080]
Exemplo de link: --link host.bottom=trabalho --link trabalho.right=outro   (bordas: right/left/top/bottom ou direita/esquerda/topo/baixo)");
