using System.Buffers.Binary;
using System.Text;

namespace SDrawLink.Protocol;

public static class Ports
{
    public const int Tcp = 47800;        // controllo + video
    public const int Input = 47801;      // penna/touch (UDP)
    public const int Discovery = 47802;  // ricerca PC in rete (UDP broadcast)
    public const ushort ProtocolVersion = 3;
}

public enum MsgType : byte
{
    Hello = 1,          // C→S
    PairRequired = 2,   // S→C
    PairCode = 3,       // C→S
    Welcome = 4,        // S→C
    Rejected = 5,       // S→C
    MonitorList = 6,    // S→C
    SelectMonitor = 7,  // C→S
    VideoFormat = 8,    // S→C
    VideoFrame = 9,     // S→C
    RequestKeyframe = 10, // C→S
    Ping = 11,          // C→S
    Pong = 12,          // S→C
    Settings = 13,      // S→C
    Key = 14,           // C→S
    Stats = 15,         // C→S
    Bye = 16,           // entrambi
    Shortcut = 17,      // C→S
    Clipboard = 18,     // entrambi: appunti condivisi
    Mouse = 19,         // C→S: gesti delle dita tradotti in mouse
    DecoderReport = 20, // C→S: come sta decodificando il Surface
    VirtualDisplay = 21,// C→S: accendi/spegni il Surface come secondo monitor
    Notice = 22,        // S→C: messaggio da mostrare sul Surface
}

public enum ClipboardKind : byte { Text = 1, Png = 2 }

public enum MouseAction : byte
{
    Move = 1,
    LeftDown = 2,
    LeftUp = 3,
    RightClick = 4,
    Wheel = 5,       // valore = scatti verticali (120 = uno scatto)
    HWheel = 6,      // valore = scatti orizzontali
    CtrlWheel = 7,   // zoom: Ctrl + rotellina
}

/// <summary>Scorciatoie della barra strumenti del Surface.</summary>
public enum ShortcutKind : byte
{
    Undo = 1,
    Redo = 2,
}

[Flags]
public enum PenOptions : uint
{
    None = 0,
    Pressure = 1,
    Tilt = 2,
    Hover = 4,
    PalmRejection = 8,
    Clipboard = 16,
    VirtualDisplayAvailable = 32,
    VirtualDisplayOn = 64,
    VirtualDisplayUnsupported = 128, // PC con la versione dello Store: il Surface non mostra la funzione
    Default = Pressure | Tilt | Hover | PalmRejection,
}

public sealed record MonitorInfo(int Index, string Name, int Width, int Height, bool Primary);

/// <summary>Scrittura binaria little-endian di un messaggio.</summary>
public sealed class PacketWriter
{
    private byte[] _buf = new byte[256];
    public int Length { get; private set; }

    public PacketWriter(MsgType type) { U8((byte)type); }

    private void Ensure(int n)
    {
        if (Length + n <= _buf.Length) return;
        Array.Resize(ref _buf, Math.Max(_buf.Length * 2, Length + n));
    }

    public PacketWriter U8(byte v) { Ensure(1); _buf[Length++] = v; return this; }
    public PacketWriter Bool(bool v) => U8(v ? (byte)1 : (byte)0);
    public PacketWriter U16(ushort v) { Ensure(2); BinaryPrimitives.WriteUInt16LittleEndian(_buf.AsSpan(Length), v); Length += 2; return this; }
    public PacketWriter I32(int v) { Ensure(4); BinaryPrimitives.WriteInt32LittleEndian(_buf.AsSpan(Length), v); Length += 4; return this; }
    public PacketWriter U32(uint v) { Ensure(4); BinaryPrimitives.WriteUInt32LittleEndian(_buf.AsSpan(Length), v); Length += 4; return this; }
    public PacketWriter U64(ulong v) { Ensure(8); BinaryPrimitives.WriteUInt64LittleEndian(_buf.AsSpan(Length), v); Length += 8; return this; }
    public PacketWriter F64(double v) { Ensure(8); BinaryPrimitives.WriteDoubleLittleEndian(_buf.AsSpan(Length), v); Length += 8; return this; }
    public PacketWriter F32(float v) { Ensure(4); BinaryPrimitives.WriteSingleLittleEndian(_buf.AsSpan(Length), v); Length += 4; return this; }
    public PacketWriter Guid(Guid g) { Ensure(16); g.TryWriteBytes(_buf.AsSpan(Length)); Length += 16; return this; }

    public PacketWriter Str(string s)
    {
        byte[] b = Encoding.UTF8.GetBytes(s);
        U16((ushort)b.Length);
        return Bytes(b);
    }

    public PacketWriter Bytes(ReadOnlySpan<byte> b)
    {
        Ensure(b.Length);
        b.CopyTo(_buf.AsSpan(Length));
        Length += b.Length;
        return this;
    }

    public PacketWriter Blob(ReadOnlySpan<byte> b) { I32(b.Length); return Bytes(b); }

    public ReadOnlyMemory<byte> ToMemory() => new(_buf, 0, Length);
}

/// <summary>Lettura binaria little-endian di un messaggio.</summary>
public ref struct PacketReader
{
    private readonly ReadOnlySpan<byte> _s;
    private int _p;

    public PacketReader(ReadOnlySpan<byte> s) { _s = s; _p = 0; }

    public readonly int Remaining => _s.Length - _p;
    public byte U8() => _s[_p++];
    public bool Bool() => U8() != 0;
    public ushort U16() { var v = BinaryPrimitives.ReadUInt16LittleEndian(_s[_p..]); _p += 2; return v; }
    public int I32() { var v = BinaryPrimitives.ReadInt32LittleEndian(_s[_p..]); _p += 4; return v; }
    public uint U32() { var v = BinaryPrimitives.ReadUInt32LittleEndian(_s[_p..]); _p += 4; return v; }
    public ulong U64() { var v = BinaryPrimitives.ReadUInt64LittleEndian(_s[_p..]); _p += 8; return v; }
    public double F64() { var v = BinaryPrimitives.ReadDoubleLittleEndian(_s[_p..]); _p += 8; return v; }
    public float F32() { var v = BinaryPrimitives.ReadSingleLittleEndian(_s[_p..]); _p += 4; return v; }
    public Guid Guid() { var g = new Guid(_s.Slice(_p, 16)); _p += 16; return g; }
    public string Str() { int n = U16(); var s = Encoding.UTF8.GetString(_s.Slice(_p, n)); _p += n; return s; }
    public ReadOnlySpan<byte> Blob() { int n = I32(); var b = _s.Slice(_p, n); _p += n; return b; }
}
