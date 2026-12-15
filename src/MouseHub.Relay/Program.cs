using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;

// Relay: o host cria uma sessão (recebe um código); os clientes entram com o código e um nome.
// Cada cliente recebe um id (1..99). Frames do host: [alvo:1][mensagem:13]; alvo 0 = todos.
// O host recebe "ROSTER:1=nome;2=nome" sempre que a lista de máquinas muda.

var sessions = new ConcurrentDictionary<string, Session>();
var builder = WebApplication.CreateBuilder(args);
builder.WebHost.UseUrls(Environment.GetEnvironmentVariable("MOUSEHUB_URLS") ?? "http://0.0.0.0:5080");
var app = builder.Build();
app.UseWebSockets(new WebSocketOptions { KeepAliveInterval = TimeSpan.FromSeconds(20) });

app.MapGet("/", () => "MouseHub relay ok");

app.Map("/ws", async ctx =>
{
    if (!ctx.WebSockets.IsWebSocketRequest) { ctx.Response.StatusCode = 400; return; }
    var role = ctx.Request.Query["role"].ToString();

    if (role == "host")
    {
        var code = NewCode();
        var session = new Session();
        sessions[code] = session;
        using var ws = await ctx.WebSockets.AcceptWebSocketAsync();
        session.Host = ws;
        await Send(ws, session.HostLock, Encoding.UTF8.GetBytes("CODE:" + code), WebSocketMessageType.Text);
        Console.WriteLine($"[{code}] host conectado");
        var buf = new byte[64];
        try
        {
            while (ws.State == WebSocketState.Open)
            {
                var r = await ws.ReceiveAsync(buf, default);
                if (r.MessageType == WebSocketMessageType.Close) break;
                if (r.MessageType != WebSocketMessageType.Binary || !r.EndOfMessage || r.Count != 14) continue;
                var data = buf.AsMemory(1, 13);
                byte target = buf[0];
                if (target == 0)
                    foreach (var c in session.Clients.Values) await Send(c.Ws, c.Lock, data, WebSocketMessageType.Binary);
                else if (session.Clients.TryGetValue(target, out var one))
                    await Send(one.Ws, one.Lock, data, WebSocketMessageType.Binary);
            }
        }
        catch { }
        sessions.TryRemove(code, out _);
        foreach (var c in session.Clients.Values)
            try { await c.Ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "host saiu", default); } catch { }
        Console.WriteLine($"[{code}] sessão encerrada");
    }
    else if (role == "client")
    {
        var code = ctx.Request.Query["code"].ToString().ToUpperInvariant();
        if (!sessions.TryGetValue(code, out var session) || session.Host is null) { ctx.Response.StatusCode = 404; return; }
        var name = new string(ctx.Request.Query["name"].ToString().Where(ch => char.IsLetterOrDigit(ch) || ch is '-' or '_' or ' ' or '.').Take(20).ToArray());
        if (name.Length == 0) name = "maquina";

        ClientInfo? info = null;
        lock (session)
        {
            for (byte id = 1; id <= 99 && info is null; id++)
                if (!session.Clients.ContainsKey(id)) info = new ClientInfo { Id = id, Name = name };
            if (info is not null) session.Clients[info.Id] = info;
        }
        if (info is null) { ctx.Response.StatusCode = 503; return; }

        using var ws = await ctx.WebSockets.AcceptWebSocketAsync();
        info.Ws = ws;
        await Send(ws, info.Lock, Encoding.UTF8.GetBytes($"ID:{info.Id}"), WebSocketMessageType.Text);
        await Roster(session);
        Console.WriteLine($"[{code}] {info.Id}={info.Name} entrou ({session.Clients.Count})");
        var buf = new byte[64];
        try
        {
            while (ws.State == WebSocketState.Open)
            {
                var r = await ws.ReceiveAsync(buf, default);
                if (r.MessageType == WebSocketMessageType.Close) break;
                if (r.MessageType == WebSocketMessageType.Text && r.EndOfMessage)
                {
                    var t = Encoding.UTF8.GetString(buf, 0, r.Count);
                    var p = t.StartsWith("SIZE:") ? t[5..].Split('x') : Array.Empty<string>();
                    if (p.Length == 2 && int.TryParse(p[0], out var cw) && int.TryParse(p[1], out var ch)) { info.W = cw; info.H = ch; await Roster(session); }
                }
            }
        }
        catch { }
        session.Clients.TryRemove(info.Id, out _);
        await Roster(session);
        Console.WriteLine($"[{code}] {info.Id}={info.Name} saiu ({session.Clients.Count})");
    }
    else ctx.Response.StatusCode = 400;
});

app.Run();

string NewCode()
{
    const string alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789"; // sem 0/O/1/I
    while (true)
    {
        var code = new string(Enumerable.Range(0, 6).Select(_ => alphabet[RandomNumberGenerator.GetInt32(alphabet.Length)]).ToArray());
        if (!sessions.ContainsKey(code)) return code;
    }
}

static async Task Send(WebSocket ws, SemaphoreSlim gate, ReadOnlyMemory<byte> data, WebSocketMessageType type)
{
    await gate.WaitAsync();
    try { if (ws.State == WebSocketState.Open) await ws.SendAsync(data, type, true, default); }
    catch { }
    finally { gate.Release(); }
}

static Task Roster(Session s)
{
    if (s.Host is null) return Task.CompletedTask;
    var text = "ROSTER:" + string.Join(";", s.Clients.Values.OrderBy(c => c.Id).Select(c => $"{c.Id}={c.Name}|{c.W}x{c.H}"));
    return Send(s.Host, s.HostLock, Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text);
}

class ClientInfo
{
    public byte Id; public string Name = ""; public WebSocket Ws = null!; public int W, H;
    public SemaphoreSlim Lock { get; } = new(1, 1);
}

class Session
{
    public ConcurrentDictionary<byte, ClientInfo> Clients { get; } = new();
    public WebSocket? Host;
    public SemaphoreSlim HostLock { get; } = new(1, 1);
}
