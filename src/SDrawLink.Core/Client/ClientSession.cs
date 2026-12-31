using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using SDrawLink.Common;
using SDrawLink.Protocol;
using SDrawLink.Video;
using static SDrawLink.Common.Lingua;

namespace SDrawLink.Client;

public enum InputMode { PenOnly = 0, PenAndTouch = 1 }
public enum FingerMode { NativeTouch = 0, MouseGestures = 1 }
public enum ToolbarMode { Auto = 0, Always = 1, Hidden = 2 }

public sealed class ClientSettings
{
    public Guid ClientId { get; set; } = Guid.NewGuid();
    public Dictionary<string, string> Tokens { get; set; } = new();
    public string LastServerId { get; set; } = "";
    public string LastManualAddress { get; set; } = "";
    public InputMode Input { get; set; } = InputMode.PenAndTouch;
    public FingerMode Fingers { get; set; } = FingerMode.NativeTouch;
    public ToolbarMode Toolbar { get; set; } = ToolbarMode.Auto;
    public bool ToolbarRight { get; set; }
    public bool ShowStatus { get; set; } = true;
    public bool PredictiveInk { get; set; } = true;
    public bool UseGpuDecode { get; set; } = true;
    /// <summary>"auto" (lingua dell'installazione o di Windows), "it" o "en".</summary>
    public string Language { get; set; } = "auto";
    public int SettingsVersion { get; set; }
}

public sealed class ClientStats
{
    public double RttMs { get; init; }
    public double DecodeMs { get; init; }
    public double Fps { get; init; }
    public string Codec { get; init; } = "";
    public bool Full444 { get; init; }
    public bool Hardware { get; init; }
    public int VideoWidth { get; init; }
    public int VideoHeight { get; init; }
    /// <summary>Ritardo misurato dalla penna all'immagine aggiornata sul Surface.</summary>
    public double InputToPhotonMs { get; init; }
}

/// <summary>Allocatore di riserva: memoria gestita bloccata (se non c'è un presentatore GDI).</summary>
public sealed class PinnedAllocator : IFrameAllocator
{
    public void Allocate(FrameBuffer fb, int w, int h)
    {
        var arr = GC.AllocateUninitializedArray<byte>(w * h * 4, pinned: true);
        unsafe { fixed (byte* p = arr) fb.Data = (IntPtr)p; }
        fb.Width = w; fb.Height = h; fb.Stride = w * 4; fb.Native = arr;
    }
    public void Free(FrameBuffer fb) { fb.Native = null; fb.Data = IntPtr.Zero; }
}

/// <summary>
/// Lato Surface: connessione al PC, ricezione e decodifica del video, invio di penna, dita e tasti,
/// appunti condivisi.
/// </summary>
public sealed class ClientSession : IDisposable
{
    private readonly ClientSettings _settings;
    private FramedConnection? _conn;
    private UdpClient? _udp;
    private ulong _sessionKey;
    private uint _seq;
    private readonly byte[] _udpBuf = new byte[256];
    private readonly object _udpGate = new();

    private readonly BlockingCollection<(byte[] Data, double CaptureMs, uint InputSeq, bool Key)> _decodeQueue =
        new(new ConcurrentQueue<(byte[], double, uint, bool)>(), 120);
    private Thread? _decodeThread;
    private Timer? _timer;
    private volatile bool _running;
    private bool _waitingKeyframe = true;
    private bool _hwAvailable;

    // Triplo buffer: il decoder scrive in _back, chi mostra legge da _front.
    private readonly object _bufGate = new();
    private FrameBuffer _back = new(), _ready = new(), _front = new();
    private bool _readyFresh;
    private volatile int _viewW = 1920, _viewH = 1080;
    private IFrameAllocator _allocator = new PinnedAllocator();
    private readonly List<object> _retired = new();

    // Misura del ritardo penna → immagine: istante di invio per numero di sequenza.
    private readonly double[] _sentAt = new double[4096];
    private uint _lastMeasuredSeq;

    private readonly Ema _rtt = new(0.2);
    private readonly Ema _decodeMs = new(0.1);
    private readonly Ema _i2p = new(0.15);
    private readonly RateCounter _fps = new();
    private volatile string _codec = "";
    private volatile bool _formatChanged = true;
    private int _videoW, _videoH;
    private bool _decoderHw;
    private int _framesSinceOpen;

    public string ServerName { get; private set; } = "";
    public string ServerId { get; private set; } = "";
    public IPAddress? ServerAddress { get; private set; }
    public List<MonitorInfo> Monitors { get; private set; } = new();
    public int ActiveMonitor { get; private set; }
    public PenOptions PenOptions { get; private set; } = PenOptions.Default;
    public bool Full444 { get; private set; }
    public int CapMbps { get; private set; }
    /// <summary>Ultimo numero di sequenza dell'input già applicato sul PC, per l'immagine mostrata.</summary>
    public uint LastPresentedInputSeq { get; private set; }

    public event Action<string?>? PairingRequired;     // argomento: messaggio di errore o null
    public event Action? Connected;
    public event Action<string>? Rejected;
    public event Action<string>? Disconnected;
    public event Action? MonitorsChanged;
    public event Action? SettingsChanged;
    public event Action? FrameAvailable;                // un nuovo fotogramma è pronto (thread di decodifica)
    public event Action<double, double, bool>? CursorMoved; // x, y normalizzati 0..1, visibile
    public event Action<ClientStats>? StatsUpdated;
    public event Action<ClipboardKind, byte[]>? ClipboardReceived;
    public event Action<string>? Notice;

    public ClientSession(ClientSettings settings) => _settings = settings;

    /// <summary>Imposta chi fornisce la memoria per le immagini (es. DIB del presentatore GDI).</summary>
    public void SetAllocator(IFrameAllocator allocator)
    {
        lock (_bufGate)
        {
            _allocator = allocator;
            // I buffer già creati con l'allocatore precedente verranno ricreati al prossimo fotogramma.
            foreach (var fb in new[] { _back, _ready, _front })
            {
                if (fb.Native != null) _retired.Add(fb.Native); // la memoria resta viva finché il decoder potrebbe usarla
                fb.Width = 0; fb.Height = 0; fb.Data = IntPtr.Zero; fb.Native = null;
            }
        }
    }

    public async Task ConnectAsync(IPAddress address, int port, string? knownServerId, CancellationToken ct = default)
    {
        if (!FFmpegLoader.EnsureLoaded()) throw new InvalidOperationException(FFmpegLoader.Error);
        _hwAvailable = _settings.UseGpuDecode && VideoDecoder.ProbeHardware();

        var tcp = new TcpClient(AddressFamily.InterNetwork);
        using (var cts = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            cts.CancelAfter(TimeSpan.FromSeconds(4));
            try { await tcp.ConnectAsync(address, port, cts.Token); }
            catch (OperationCanceledException) { tcp.Dispose(); throw new TimeoutException(Tr("Il PC {0} non risponde. Controlla che S-DrawLink sia aperto e che il firewall lo consenta.", address)); }
        }

        ServerAddress = address;
        _conn = new FramedConnection(tcp);
        _conn.MessageReceived += OnMessage;
        _conn.Closed += reason => { Stop(); Disconnected?.Invoke(reason); };
        _running = true;
        _conn.Start();

        string token = knownServerId != null && _settings.Tokens.TryGetValue(knownServerId, out var t) ? t : "";
        // Caratteristiche del Surface: il PC le usa per scegliere risoluzione e codifica.
        int sw = 0, sh = 0;
        try { sw = Native.Win32.GetSystemMetrics(Native.Win32.SM_CXSCREEN); sh = Native.Win32.GetSystemMetrics(Native.Win32.SM_CYSCREEN); } catch { }
        _conn.Send(new PacketWriter(MsgType.Hello)
            .U16(Ports.ProtocolVersion).Guid(_settings.ClientId).Str(token).Str(DeviceName())
            .I32(sw).I32(sh).I32(Environment.ProcessorCount)
            .Str(System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture.ToString())
            .Bool(_hwAvailable));
    }

    private static string DeviceName()
    {
        string n = Environment.MachineName;
        return string.IsNullOrWhiteSpace(n) ? "Surface" : n;
    }

    public void SendPairCode(string code) => _conn?.Send(new PacketWriter(MsgType.PairCode).Str(code));

    private void OnMessage(MsgType type, ReadOnlySpan<byte> payload)
    {
        var r = new PacketReader(payload);
        switch (type)
        {
            case MsgType.PairRequired:
                PairingRequired?.Invoke(r.Remaining > 2 ? r.Str() : null);
                break;

            case MsgType.Rejected:
                Rejected?.Invoke(r.Str());
                break;

            case MsgType.Welcome:
            {
                string token = r.Str();
                _sessionKey = r.U64();
                int udpPort = r.U16();
                ServerName = r.Str();
                ServerId = r.Str();
                _settings.Tokens[ServerId] = token;
                _settings.LastServerId = ServerId;
                _udp = new UdpClient(AddressFamily.InterNetwork);
                _udp.Connect(new IPEndPoint(ServerAddress!, udpPort));
                StartWorkers();
                Log.Info($"Collegato a {ServerName} ({ServerAddress})");
                Connected?.Invoke();
                break;
            }

            case MsgType.MonitorList:
            {
                ActiveMonitor = r.I32();
                int n = r.I32();
                var list = new List<MonitorInfo>(n);
                for (int i = 0; i < n; i++) list.Add(new MonitorInfo(r.I32(), r.Str(), r.I32(), r.I32(), r.Bool()));
                Monitors = list;
                MonitorsChanged?.Invoke();
                break;
            }

            case MsgType.Settings:
                PenOptions = (PenOptions)r.U32();
                SettingsChanged?.Invoke();
                break;

            case MsgType.VideoFormat:
                _codec = r.Str();
                _videoW = r.I32();
                _videoH = r.I32();
                r.I32(); r.I32(); // risoluzione del monitor
                Full444 = r.Bool();
                CapMbps = r.I32();
                _waitingKeyframe = true;
                _formatChanged = true;
                Log.Info($"Video: {_codec} {_videoW}x{_videoH} {(Full444 ? "4:4:4" : "4:2:0")}, tetto {CapMbps} Mbit/s");
                break;

            case MsgType.VideoFrame:
            {
                bool key = (r.U8() & 1) != 0;
                double captureMs = r.F64();
                r.F32(); // tempo di codifica (usato dal PC per le statistiche)
                double cx = r.U16() / 65535.0, cy = r.U16() / 65535.0;
                bool cv = r.Bool();
                uint inputSeq = r.U32();
                var data = r.Blob();
                CursorMoved?.Invoke(cx, cy, cv);
                if (data.Length == 0) break;
                if (_waitingKeyframe && !key) break; // senza fotogramma chiave non si può decodificare
                _waitingKeyframe = false;
                if (!_decodeQueue.TryAdd((data.ToArray(), captureMs, inputSeq, key)))
                {
                    // Coda piena (decoder troppo lento): svuoto e riparto da un fotogramma chiave.
                    while (_decodeQueue.TryTake(out _)) { }
                    _waitingKeyframe = true;
                    RequestKeyframe();
                }
                break;
            }

            case MsgType.Pong:
                _rtt.Add(Clock.Ms - r.F64());
                break;

            case MsgType.Clipboard:
            {
                var kind = (ClipboardKind)r.U8();
                ClipboardReceived?.Invoke(kind, r.Blob().ToArray());
                break;
            }

            case MsgType.Notice:
                Notice?.Invoke(r.Str());
                break;
        }
    }

    private void StartWorkers()
    {
        _decodeThread = new Thread(DecodeLoop) { IsBackground = true, Name = "S-DrawLink decode", Priority = ThreadPriority.AboveNormal };
        _decodeThread.Start();
        _timer = new Timer(_ => Tick(), null, 0, 500);
        RequestKeyframe();
    }

    private int _tickCount;
    private void Tick()
    {
        if (!_running || _conn == null) return;
        _conn.Send(new PacketWriter(MsgType.Ping).F64(Clock.Ms));
        if (++_tickCount % 2 == 0)
        {
            _fps.Decay();
            _conn.Send(new PacketWriter(MsgType.Stats).F32((float)_rtt.Value).F32((float)_decodeMs.Value));
            _conn.Send(new PacketWriter(MsgType.DecoderReport).Bool(_decoderHw).F32((float)_decodeMs.Value).Str(_codec));
            StatsUpdated?.Invoke(new ClientStats
            {
                RttMs = _rtt.Value, DecodeMs = _decodeMs.Value, Fps = _fps.PerSecond,
                Codec = _codec, Full444 = Full444, Hardware = _decoderHw,
                VideoWidth = _videoW, VideoHeight = _videoH, InputToPhotonMs = _i2p.Value,
            });
        }
    }

    /// <summary>Dimensione in pixel dell'area in cui mostrare il video.</summary>
    public void SetViewSize(int w, int h)
    {
        _viewW = Math.Max(16, w);
        _viewH = Math.Max(16, h);
    }

    /// <summary>Calcola la dimensione del video adattata all'area, mantenendo le proporzioni.</summary>
    public static (int W, int H) Fit(int srcW, int srcH, int viewW, int viewH)
    {
        if (srcW <= 0 || srcH <= 0) return (viewW, viewH);
        double s = Math.Min(viewW / (double)srcW, viewH / (double)srcH);
        return (Math.Max(2, (int)Math.Round(srcW * s)), Math.Max(2, (int)Math.Round(srcH * s)));
    }

    private void DecodeLoop()
    {
        VideoDecoder? decoder = null;
        try
        {
            foreach (var item in _decodeQueue.GetConsumingEnumerable())
            {
                if (!_running) break;
                string codecName = _codec.StartsWith("hevc", StringComparison.Ordinal) ? "hevc" : "h264";
                if (decoder == null || _formatChanged || decoder.CodecName != codecName)
                {
                    _formatChanged = false;
                    decoder?.Dispose();
                    // Il 4:4:4 non si decodifica con la GPU: in quel caso uso direttamente il processore.
                    decoder = VideoDecoder.Create(codecName, _hwAvailable && !Full444);
                    _framesSinceOpen = 0;
                    _decodeMs.Reset();
                    if (decoder == null) { _conn?.Close(Tr("decoder non disponibile")); return; }
                }

                double t0 = Clock.Ms;
                FrameBuffer target = _back;
                bool ok = decoder.Decode(item.Data, (vw, vh) =>
                {
                    var (w, h) = Fit(vw, vh, _viewW, _viewH);
                    if (target.Width != w || target.Height != h || target.Data == IntPtr.Zero)
                        lock (_bufGate) { _allocator.Allocate(target, w, h); }
                    return (target.Data, target.Stride, w, h);
                });
                if (!ok) continue;
                _decoderHw = decoder.HardwareActive;
                // Il primo fotogramma dopo l'apertura include preparazione del decoder e dei buffer: non lo conto.
                if (++_framesSinceOpen > 3) _decodeMs.Add(Clock.Ms - t0);
                _fps.Tick();
                target.CaptureMs = item.CaptureMs;
                target.InputSeq = item.InputSeq;
                MeasureInputToPhoton(item.InputSeq);
                bool notify;
                lock (_bufGate)
                {
                    (_back, _ready) = (_ready, _back);
                    notify = !_readyFresh;
                    _readyFresh = true;
                }
                if (notify) FrameAvailable?.Invoke();
            }
        }
        catch (InvalidOperationException) { }
        catch (Exception ex) { Log.Error("Decodifica", ex); }
        finally { decoder?.Dispose(); }
    }

    /// <summary>Ritardo dall'invio di un punto della penna alla prima immagine che lo contiene.</summary>
    private void MeasureInputToPhoton(uint inputSeq)
    {
        if (inputSeq == 0 || inputSeq == _lastMeasuredSeq) return;
        _lastMeasuredSeq = inputSeq;
        LastPresentedInputSeq = inputSeq;
        double sent = _sentAt[inputSeq % (uint)_sentAt.Length];
        if (sent > 0)
        {
            double ms = Clock.Ms - sent;
            if (ms > 0 && ms < 2000) _i2p.Add(ms);
        }
    }

    /// <summary>
    /// Chiamata da chi mostra le immagini: restituisce l'ultimo fotogramma (o null se non ce n'è uno nuovo).
    /// Il buffer resta valido fino alla chiamata successiva.
    /// </summary>
    public FrameBuffer? TakeFrame()
    {
        lock (_bufGate)
        {
            if (!_readyFresh) return null;
            (_ready, _front) = (_front, _ready);
            _readyFresh = false;
            return _front;
        }
    }

    // ---------- Invio input ----------

    /// <summary>Invia un campione della penna; restituisce il numero di sequenza usato.</summary>
    public uint SendPen(in PenSample s)
    {
        if (_udp == null) return 0;
        lock (_udpGate)
        {
            uint seq = ++_seq;
            if (s.Phase is PenPhase.Down or PenPhase.Move) _sentAt[seq % (uint)_sentAt.Length] = Clock.Ms;
            int n = InputPacket.WritePen(_udpBuf, _sessionKey, seq, s);
            // Gli eventi importanti (tocco, stacco, uscita) li ripeto: se un pacchetto UDP si perde, ne arriva un altro.
            int copies = s.Phase is PenPhase.Down or PenPhase.Up or PenPhase.Leave ? 3 : 1;
            for (int i = 0; i < copies; i++)
            {
                try { _udp.Send(_udpBuf, n); } catch { }
            }
            return seq;
        }
    }

    public void SendTouch(in TouchContact c)
    {
        if (_udp == null) return;
        lock (_udpGate)
        {
            uint seq = ++_seq;
            ReadOnlySpan<TouchContact> one = stackalloc TouchContact[] { c };
            int n = InputPacket.WriteTouch(_udpBuf, _sessionKey, seq, one);
            int copies = c.Phase is TouchPhase.Down or TouchPhase.Up or TouchPhase.Cancel ? 3 : 1;
            for (int i = 0; i < copies; i++)
            {
                try { _udp.Send(_udpBuf, n); } catch { }
            }
        }
    }

    public void SendMouse(MouseAction a, ushort x, ushort y, int value) =>
        _conn?.Send(new PacketWriter(MsgType.Mouse).U8((byte)a).U16(x).U16(y).I32(value));

    public void SendKey(ushort vk, bool down) => _conn?.Send(new PacketWriter(MsgType.Key).U16(vk).Bool(down));
    public void SendShortcut(ShortcutKind k) => _conn?.Send(new PacketWriter(MsgType.Shortcut).U8((byte)k));
    public void SelectMonitor(int index) => _conn?.Send(new PacketWriter(MsgType.SelectMonitor).I32(index));
    public void RequestKeyframe() => _conn?.Send(new PacketWriter(MsgType.RequestKeyframe));
    public void SetVirtualDisplay(bool on) => _conn?.Send(new PacketWriter(MsgType.VirtualDisplay).Bool(on));

    public void SendClipboard(ClipboardKind kind, byte[] data)
    {
        if ((PenOptions & PenOptions.Clipboard) == 0 || data.Length > 16 * 1024 * 1024) return;
        _conn?.Send(new PacketWriter(MsgType.Clipboard).U8((byte)kind).Blob(data));
    }

    private void Stop()
    {
        if (!_running) return;
        _running = false;
        _timer?.Dispose();
        _decodeQueue.CompleteAdding();
        try { _udp?.Dispose(); } catch { }
        _udp = null;
    }

    public void Disconnect() => _conn?.Close(Tr("disconnesso dal Surface"));

    public void Dispose()
    {
        _conn?.Close("chiusura");
        Stop();
    }
}
