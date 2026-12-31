using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net.Sockets;
using SDrawLink.Common;
using static SDrawLink.Common.Lingua;

namespace SDrawLink.Protocol;

public delegate void MessageHandler(MsgType type, ReadOnlySpan<byte> payload);

/// <summary>
/// Connessione TCP a messaggi: [u32 lunghezza][u8 tipo][dati].
/// Invio su un thread dedicato con due code: controllo (priorità alta) e video.
/// </summary>
public sealed class FramedConnection : IDisposable
{
    private const int MaxMessage = 32 * 1024 * 1024;

    private readonly TcpClient _tcp;
    private readonly NetworkStream _stream;
    private readonly ConcurrentQueue<ReadOnlyMemory<byte>> _control = new();
    private readonly ConcurrentQueue<ReadOnlyMemory<byte>> _video = new();
    private readonly AutoResetEvent _signal = new(false);
    private readonly CancellationTokenSource _cts = new();
    private long _pendingVideoBytes;
    private int _closed;

    public event MessageHandler? MessageReceived;
    public event Action<string>? Closed;

    public System.Net.IPEndPoint RemoteEndPoint { get; }
    public System.Net.IPEndPoint LocalEndPoint { get; }

    /// <summary>Byte video ancora in coda: serve a saltare fotogrammi se la rete è lenta.</summary>
    public long PendingVideoBytes => Interlocked.Read(ref _pendingVideoBytes);
    public int PendingVideoFrames => _video.Count;

    public FramedConnection(TcpClient tcp)
    {
        _tcp = tcp;
        _tcp.NoDelay = true;
        _tcp.SendBufferSize = 2 * 1024 * 1024;
        _tcp.ReceiveBufferSize = 2 * 1024 * 1024;
        _stream = tcp.GetStream();
        RemoteEndPoint = (System.Net.IPEndPoint)tcp.Client.RemoteEndPoint!;
        LocalEndPoint = (System.Net.IPEndPoint)tcp.Client.LocalEndPoint!;
    }

    public void Start()
    {
        new Thread(ReceiveLoop) { IsBackground = true, Name = "S-DrawLink TCP rx", Priority = ThreadPriority.AboveNormal }.Start();
        new Thread(SendLoop) { IsBackground = true, Name = "S-DrawLink TCP tx", Priority = ThreadPriority.AboveNormal }.Start();
    }

    public void Send(PacketWriter w) => Enqueue(_control, w.ToMemory(), false);

    public void SendVideo(PacketWriter w) => Enqueue(_video, w.ToMemory(), true);

    private void Enqueue(ConcurrentQueue<ReadOnlyMemory<byte>> q, ReadOnlyMemory<byte> msg, bool video)
    {
        if (_closed != 0) return;
        byte[] framed = new byte[4 + msg.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(framed, (uint)msg.Length);
        msg.Span.CopyTo(framed.AsSpan(4));
        if (video) Interlocked.Add(ref _pendingVideoBytes, framed.Length);
        q.Enqueue(framed);
        _signal.Set();
    }

    private void SendLoop()
    {
        try
        {
            while (!_cts.IsCancellationRequested)
            {
                bool sent = false;
                while (_control.TryDequeue(out var c)) { _stream.Write(c.Span); sent = true; }
                if (_video.TryDequeue(out var v))
                {
                    _stream.Write(v.Span);
                    Interlocked.Add(ref _pendingVideoBytes, -v.Length);
                    sent = true;
                }
                if (!sent) _signal.WaitOne(50);
            }
        }
        catch (Exception ex) { Close(Tr("invio interrotto: {0}", ex.Message)); }
    }

    private void ReceiveLoop()
    {
        byte[] header = new byte[4];
        byte[] buffer = ArrayPool<byte>.Shared.Rent(64 * 1024);
        try
        {
            while (!_cts.IsCancellationRequested)
            {
                ReadExactly(header, 4);
                int len = (int)BinaryPrimitives.ReadUInt32LittleEndian(header);
                if (len <= 0 || len > MaxMessage) throw new InvalidDataException($"messaggio non valido ({len} byte)");
                if (buffer.Length < len)
                {
                    ArrayPool<byte>.Shared.Return(buffer);
                    buffer = ArrayPool<byte>.Shared.Rent(len);
                }
                ReadExactly(buffer, len);
                var type = (MsgType)buffer[0];
                if (type == MsgType.Bye) { Close(Tr("chiusa dall'altro lato")); return; }
                try { MessageReceived?.Invoke(type, new ReadOnlySpan<byte>(buffer, 1, len - 1)); }
                catch (Exception ex) { Log.Error($"Errore gestendo il messaggio {type}", ex); }
            }
        }
        catch (Exception ex) { Close(ex is EndOfStreamException ? Tr("connessione chiusa") : Tr("ricezione interrotta: {0}", ex.Message)); }
        finally { ArrayPool<byte>.Shared.Return(buffer); }
    }

    private void ReadExactly(byte[] buf, int count)
    {
        int read = 0;
        while (read < count)
        {
            int n = _stream.Read(buf, read, count - read);
            if (n <= 0) throw new EndOfStreamException();
            read += n;
        }
    }

    public void Close(string reason)
    {
        if (Interlocked.Exchange(ref _closed, 1) != 0) return;
        try
        {
            // Saluto best-effort, poi chiusura.
            byte[] bye = { 1, 0, 0, 0, (byte)MsgType.Bye };
            _stream.Write(bye);
        }
        catch { }
        _cts.Cancel();
        _signal.Set();
        try { _tcp.Close(); } catch { }
        Log.Info($"Connessione {RemoteEndPoint} chiusa: {reason}");
        Closed?.Invoke(reason);
    }

    public void Dispose() => Close("terminata");
}
