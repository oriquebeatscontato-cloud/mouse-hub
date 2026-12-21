using System;
using System.IO;
using System.Text;

namespace MouseHub;

enum MsgType : byte
{
    Move = 1,   // A = dx, B = dy (relativo; não usado pelo host atual)
    Mouse = 2,  // A = MOUSEEVENTF flags, B = mouseData
    Key = 3,    // A = virtual key, B = scan, C = bit0 extended, bit1 key-up
    Pos = 4,    // A = x, B = y absolutos na tela virtual do cliente
}

struct InputMessage
{
    public const int Size = 13;
    public MsgType Type;
    public int A, B, C;

    public InputMessage(MsgType t, int a, int b, int c = 0) { Type = t; A = a; B = b; C = c; }

    public void WriteTo(byte[] d, int o)
    {
        d[o] = (byte)Type;
        Buffer.BlockCopy(BitConverter.GetBytes(A), 0, d, o + 1, 4);
        Buffer.BlockCopy(BitConverter.GetBytes(B), 0, d, o + 5, 4);
        Buffer.BlockCopy(BitConverter.GetBytes(C), 0, d, o + 9, 4);
    }

    public static bool TryRead(byte[] d, out InputMessage m)
    {
        m = default(InputMessage);
        if (d == null || d.Length != Size) return false;
        m = new InputMessage((MsgType)d[0], BitConverter.ToInt32(d, 1), BitConverter.ToInt32(d, 5), BitConverter.ToInt32(d, 9));
        return true;
    }
}

static class FrameType
{
    public const byte Hello = 1;    // cliente -> host: "MH2|CODIGO|nome|W|H"
    public const byte Welcome = 2;  // host -> cliente: "id|nomeDoHost"
    public const byte Error = 3;    // host -> cliente: texto
    public const byte Input = 4;    // host -> cliente: InputMessage
    public const byte Layout = 5;   // host -> cliente: texto com o mapa
    public const byte Active = 6;   // host -> cliente: "1" controlada agora / "0" em espera
    public const byte Size = 7;     // cliente -> host: "W|H"
    // Compartilhamento (opcional). Corpo: [destino:1][origem:1][dados]. O host roteia e carimba a origem.
    public const byte Clip = 8;       // texto UTF-8 da área de transferência
    public const byte ClipPull = 9;   // pede o texto copiado do destino
    public const byte FileOffer = 10; // "id|tamanho|nome"
    public const byte FileReply = 11; // "id|1|" aceito, "id|0|motivo" recusado
    public const byte FileData = 12;  // [id:4][bytes]
    public const byte FileEnd = 13;   // [id:4]
    public const byte FileCancel = 14;// [id:4]
    public const byte Note = 15;      // aviso em texto
    // Áudio entre máquinas (opcional). Audio: PCM 16 bits, estéreo, 48 kHz, blocos de 20 ms. Vai com destino AudioDst
    // ("a saída principal", resolvida pelo host). AudioCtl: texto, "sink|on" / "sink|off" (cliente -> host) e "sink|id|nome" (host -> todos).
    public const byte Audio = 16;
    public const byte AudioCtl = 17;
    public const int AudioDst = 253;
    // Espelhamento de janela (opcional, só visualização). Quem quer ver (visualizador) pede a lista de janelas, escolhe uma e a
    // origem manda quadros JPEG. Video: [fluxo:2][quadro:4][indice:1][total:1][dados]; total 0 = aviso de estado (texto).
    public const byte WinReq = 18;      // pede a lista de janelas
    public const byte WinList = 19;     // "handle|minimizada|programa|título" por linha
    public const byte MirrorStart = 20; // "fluxo|handle|larguraMax|fps"
    public const byte MirrorStop = 21;  // "v|fluxo" (visualizador encerra) ou "s|fluxo" (origem encerrou)
    public const byte Video = 22;
    public const byte MirrorInput = 23; // visualizador -> origem: [fluxo:2][tipo:1][a:4][b:4][c:4]
    public static bool IsShare(byte t) { return t >= Clip && t <= MirrorInput; }
}

/// <summary>Quadro TCP: [tamanho:2 LE][tipo:1][carga]. O tamanho conta o tipo + carga.</summary>
static class Wire
{
    public static byte[] Build(byte type, byte[] payload)
    {
        int len = 1 + (payload == null ? 0 : payload.Length);
        var f = new byte[2 + len];
        f[0] = (byte)(len & 0xFF); f[1] = (byte)(len >> 8); f[2] = type;
        if (payload != null) Buffer.BlockCopy(payload, 0, f, 3, payload.Length);
        return f;
    }

    public static byte[] BuildText(byte type, string text) { return Build(type, Encoding.UTF8.GetBytes(text)); }

    public static byte[] BuildInput(InputMessage m)
    {
        var f = new byte[3 + InputMessage.Size];
        f[0] = (byte)(1 + InputMessage.Size); f[1] = 0; f[2] = FrameType.Input;
        m.WriteTo(f, 3);
        return f;
    }

    public static bool Read(Stream s, out byte type, out byte[] payload)
    {
        type = 0; payload = null;
        try
        {
            var h = new byte[2];
            if (!ReadExact(s, h, 2)) return false;
            int len = h[0] | (h[1] << 8);
            if (len < 1) return false;
            var b = new byte[len];
            if (!ReadExact(s, b, len)) return false;
            type = b[0];
            payload = new byte[len - 1];
            Buffer.BlockCopy(b, 1, payload, 0, len - 1);
            return true;
        }
        catch { return false; }
    }

    static bool ReadExact(Stream s, byte[] buf, int n)
    {
        int got = 0;
        while (got < n)
        {
            int r = s.Read(buf, got, n - got);
            if (r <= 0) return false;
            got += r;
        }
        return true;
    }
}
