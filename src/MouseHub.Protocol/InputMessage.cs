using System.Buffers.Binary;

namespace MouseHub.Protocol;

public enum MsgType : byte
{
    Move = 1,   // A = dx, B = dy
    Mouse = 2,  // A = MOUSEEVENTF flags, B = mouseData (wheel delta / xbutton)
    Key = 3,    // A = virtual key, B = scan code, C = bit0 extended, bit1 key-up
    Pos = 4,    // A = x, B = y absolutos (pixels da tela virtual do cliente, origem 0,0)
}

/// <summary>Mensagem binária fixa de 13 bytes (baixa latência, sem alocação de JSON).</summary>
public readonly record struct InputMessage(MsgType Type, int A, int B, int C = 0)
{
    public const int Size = 13;

    public void WriteTo(Span<byte> d)
    {
        d[0] = (byte)Type;
        BinaryPrimitives.WriteInt32LittleEndian(d[1..], A);
        BinaryPrimitives.WriteInt32LittleEndian(d[5..], B);
        BinaryPrimitives.WriteInt32LittleEndian(d[9..], C);
    }

    public static bool TryRead(ReadOnlySpan<byte> s, out InputMessage m)
    {
        m = default;
        if (s.Length != Size) return false;
        m = new InputMessage((MsgType)s[0],
            BinaryPrimitives.ReadInt32LittleEndian(s[1..]),
            BinaryPrimitives.ReadInt32LittleEndian(s[5..]),
            BinaryPrimitives.ReadInt32LittleEndian(s[9..]));
        return true;
    }
}
