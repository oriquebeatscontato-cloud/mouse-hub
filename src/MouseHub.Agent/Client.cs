using System.Net.WebSockets;
using System.Runtime.InteropServices;
using MouseHub.Protocol;
using static MouseHub.Agent.Native;

namespace MouseHub.Agent;

/// <summary>Máquina controlada: recebe eventos do host (via relay) e injeta com SendInput.</summary>
static class Client
{
    public static async Task Run(string server, string code, string name)
    {
        using var ws = new ClientWebSocket();
        try { await ws.ConnectAsync(new Uri($"{server}/ws?role=client&code={code}&name={Uri.EscapeDataString(name)}"), default); }
        catch { Console.WriteLine("Não foi possível entrar: código inválido ou servidor fora do ar."); return; }
        Console.WriteLine($"Conectado à sessão {code.ToUpperInvariant()}. Ctrl+C = sair.");

        var size = System.Text.Encoding.UTF8.GetBytes($"SIZE:{GetSystemMetrics(78)}x{GetSystemMetrics(79)}");
        await ws.SendAsync(size, WebSocketMessageType.Text, true, default);

        var buf = new byte[64];
        while (ws.State == WebSocketState.Open)
        {
            var r = await ws.ReceiveAsync(buf, default);
            if (r.MessageType == WebSocketMessageType.Close) break;
            if (r.MessageType == WebSocketMessageType.Text)
            {
                var t = System.Text.Encoding.UTF8.GetString(buf, 0, r.Count);
                if (t.StartsWith("ID:")) Console.WriteLine($"Esta é a máquina {t[3..]} ({name}). No host: Ctrl+Alt+F{t[3..]} para controlá-la.");
                continue;
            }
            if (InputMessage.TryRead(buf.AsSpan(0, r.Count), out var m)) Inject(m);
        }
        Console.WriteLine("Sessão encerrada.");
    }

    static void Inject(InputMessage m)
    {
        var inp = new INPUT();
        switch (m.Type)
        {
            case MsgType.Move:
                inp.type = 0;
                inp.u.mi = new MOUSEINPUT { dx = m.A, dy = m.B, dwFlags = MOUSEEVENTF_MOVE };
                break;
            case MsgType.Mouse:
                inp.type = 0;
                inp.u.mi = new MOUSEINPUT { dwFlags = (uint)m.A, mouseData = (uint)m.B };
                break;
            case MsgType.Key:
                inp.type = 1;
                inp.u.ki = new KEYBDINPUT
                {
                    wVk = (ushort)m.A, wScan = (ushort)m.B,
                    dwFlags = ((m.C & 1) != 0 ? KEYEVENTF_EXTENDEDKEY : 0) | ((m.C & 2) != 0 ? KEYEVENTF_KEYUP : 0),
                };
                break;
            case MsgType.Pos:
                {
                    int vw = Math.Max(2, GetSystemMetrics(78)), vh = Math.Max(2, GetSystemMetrics(79));
                    inp.type = 0;
                    inp.u.mi = new MOUSEINPUT
                    {
                        dx = (int)(Math.Clamp(m.A, 0, vw - 1) * 65535L / (vw - 1)),
                        dy = (int)(Math.Clamp(m.B, 0, vh - 1) * 65535L / (vh - 1)),
                        dwFlags = MOUSEEVENTF_MOVE | ABSOLUTE | VIRTUALDESK,
                    };
                    break;
                }
            default: return;
        }
        SendInput(1, new[] { inp }, Marshal.SizeOf<INPUT>());
    }
}
