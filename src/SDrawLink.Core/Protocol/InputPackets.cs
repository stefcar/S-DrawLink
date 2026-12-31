using System.Buffers.Binary;

namespace SDrawLink.Protocol;

public enum PenPhase : byte
{
    Hover = 0,   // in aria, sopra lo schermo
    Down = 1,    // la punta tocca lo schermo
    Move = 2,    // movimento con punta appoggiata
    Up = 3,      // la punta si stacca
    Leave = 4,   // la penna esce dal raggio d'azione
}

public enum TouchPhase : byte
{
    Down = 1,
    Move = 2,
    Up = 3,
    Cancel = 4,
}

[Flags]
public enum PenButtons : byte
{
    None = 0,
    Barrel = 1,
    Eraser = 2,
    Inverted = 4,
}

public struct PenSample
{
    public PenPhase Phase;
    public ushort X, Y;          // coordinate normalizzate 0..65535 sull'area video
    public ushort Pressure;      // 0..1024
    public sbyte TiltX, TiltY;   // -90..90
    public ushort Rotation;      // 0..359
    public PenButtons Buttons;
}

public struct TouchContact
{
    public byte Id;
    public TouchPhase Phase;
    public ushort X, Y;
}

/// <summary>
/// Pacchetti UDP di input: [u64 chiave sessione][u32 sequenza][u8 tipo][dati].
/// La chiave impedisce a chiunque altro in rete di iniettare input nel PC.
/// </summary>
public static class InputPacket
{
    public const byte KindPen = 1;
    public const byte KindTouch = 2;
    public const int HeaderSize = 13;
    public const int PenSize = HeaderSize + 1 + 12;
    public const int MaxTouch = 10;

    public static int WritePen(Span<byte> b, ulong key, uint seq, in PenSample s)
    {
        WriteHeader(b, key, seq, KindPen);
        int p = HeaderSize;
        b[p++] = (byte)s.Phase;
        BinaryPrimitives.WriteUInt16LittleEndian(b[p..], s.X); p += 2;
        BinaryPrimitives.WriteUInt16LittleEndian(b[p..], s.Y); p += 2;
        BinaryPrimitives.WriteUInt16LittleEndian(b[p..], s.Pressure); p += 2;
        b[p++] = (byte)s.TiltX;
        b[p++] = (byte)s.TiltY;
        BinaryPrimitives.WriteUInt16LittleEndian(b[p..], s.Rotation); p += 2;
        b[p++] = (byte)s.Buttons;
        b[p++] = 0; // riservato
        return p;
    }

    public static int WriteTouch(Span<byte> b, ulong key, uint seq, ReadOnlySpan<TouchContact> contacts)
    {
        WriteHeader(b, key, seq, KindTouch);
        int p = HeaderSize;
        int n = Math.Min(contacts.Length, MaxTouch);
        b[p++] = (byte)n;
        for (int i = 0; i < n; i++)
        {
            b[p++] = contacts[i].Id;
            b[p++] = (byte)contacts[i].Phase;
            BinaryPrimitives.WriteUInt16LittleEndian(b[p..], contacts[i].X); p += 2;
            BinaryPrimitives.WriteUInt16LittleEndian(b[p..], contacts[i].Y); p += 2;
        }
        return p;
    }

    private static void WriteHeader(Span<byte> b, ulong key, uint seq, byte kind)
    {
        BinaryPrimitives.WriteUInt64LittleEndian(b, key);
        BinaryPrimitives.WriteUInt32LittleEndian(b[8..], seq);
        b[12] = kind;
    }

    public static bool TryReadHeader(ReadOnlySpan<byte> b, out ulong key, out uint seq, out byte kind)
    {
        key = 0; seq = 0; kind = 0;
        if (b.Length < HeaderSize) return false;
        key = BinaryPrimitives.ReadUInt64LittleEndian(b);
        seq = BinaryPrimitives.ReadUInt32LittleEndian(b[8..]);
        kind = b[12];
        return true;
    }

    public static bool TryReadPen(ReadOnlySpan<byte> b, out PenSample s)
    {
        s = default;
        if (b.Length < PenSize) return false;
        int p = HeaderSize;
        s.Phase = (PenPhase)b[p++];
        s.X = BinaryPrimitives.ReadUInt16LittleEndian(b[p..]); p += 2;
        s.Y = BinaryPrimitives.ReadUInt16LittleEndian(b[p..]); p += 2;
        s.Pressure = BinaryPrimitives.ReadUInt16LittleEndian(b[p..]); p += 2;
        s.TiltX = (sbyte)b[p++];
        s.TiltY = (sbyte)b[p++];
        s.Rotation = BinaryPrimitives.ReadUInt16LittleEndian(b[p..]); p += 2;
        s.Buttons = (PenButtons)b[p];
        return true;
    }

    public static int TryReadTouch(ReadOnlySpan<byte> b, Span<TouchContact> dest)
    {
        if (b.Length < HeaderSize + 1) return 0;
        int p = HeaderSize;
        int n = Math.Min(b[p++], Math.Min(dest.Length, MaxTouch));
        if (b.Length < p + n * 6) return 0;
        for (int i = 0; i < n; i++)
        {
            dest[i].Id = b[p++];
            dest[i].Phase = (TouchPhase)b[p++];
            dest[i].X = BinaryPrimitives.ReadUInt16LittleEndian(b[p..]); p += 2;
            dest[i].Y = BinaryPrimitives.ReadUInt16LittleEndian(b[p..]); p += 2;
        }
        return n;
    }
}
