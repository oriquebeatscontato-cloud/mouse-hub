using System;
using System.Runtime.InteropServices;
using static MouseHub.Native;

namespace MouseHub;

/// <summary>Injeta na máquina atual a entrada recebida do host.</summary>
static class Injector
{
    public static void Inject(InputMessage m)
    {
        if (Program.DryRun) return;
        var inp = new INPUT();
        switch (m.Type)
        {
            case MsgType.Pos:
                {
                    int vw = Math.Max(2, GetSystemMetrics(78)), vh = Math.Max(2, GetSystemMetrics(79));
                    inp.type = 0;
                    inp.u.mi = new MOUSEINPUT
                    {
                        dx = (int)(Clamp(m.A, 0, vw - 1) * 65535L / (vw - 1)),
                        dy = (int)(Clamp(m.B, 0, vh - 1) * 65535L / (vh - 1)),
                        dwFlags = MOUSEEVENTF_MOVE | ABSOLUTE | VIRTUALDESK,
                    };
                    break;
                }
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
            default: return;
        }
        SendInput(1, new[] { inp }, Marshal.SizeOf(typeof(INPUT)));
    }

    public static int Clamp(int v, int lo, int hi) { return v < lo ? lo : v > hi ? hi : v; }
}
