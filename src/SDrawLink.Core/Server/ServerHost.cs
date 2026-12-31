using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using SDrawLink.Capture;
using SDrawLink.Common;
using SDrawLink.Input;
using SDrawLink.Net;
using SDrawLink.Protocol;
using SDrawLink.Video;
using static SDrawLink.Common.Lingua;

namespace SDrawLink.Server;

public sealed class TrustedClient
{
    public Guid ClientId { get; set; }
    public string Name { get; set; } = "";
    public string Token { get; set; } = "";
    public DateTime PairedAt { get; set; }
}

public sealed class ServerSettings
{
    public string ServerId { get; set; } = Guid.NewGuid().ToString("N");
    public EncoderOptions Video { get; set; } = new();
    public PenSettings Pen { get; set; } = new();
    public int MonitorIndex { get; set; }
    public List<TrustedClient> Trusted { get; set; } = new();
    /// <summary>Avvio automatico all'accesso a Windows, in background.</summary>
    public bool StartWithWindows { get; set; }
    /// <summary>Chiudendo la finestra S-DrawLink resta attivo nell'area di notifica.</summary>
    public bool CloseToTray { get; set; } = true;
    /// <summary>Appunti condivisi tra PC e Surface.</summary>
    public bool ClipboardSync { get; set; } = true;
    /// <summary>Spegne il monitor virtuale quando il Surface si scollega.</summary>
    public bool VirtualDisplayOffOnDisconnect { get; set; } = true;
    /// <summary>"auto" (lingua dell'installazione o di Windows), "it" o "en".</summary>
    public string Language { get; set; } = "auto";
    /// <summary>Versione del formato: serve ad aggiornare i valori predefiniti tra una versione e l'altra.</summary>
    public int SettingsVersion { get; set; }
}

public enum ServerStatus { Starting, Waiting, Pairing, Connected, Error }

public sealed class ServerStats
{
    public double PenLatencyMs { get; init; }
    public double VideoLatencyMs { get; init; }
    public double Fps { get; init; }
    public string Codec { get; init; } = "";
    public int VideoWidth { get; init; }
    public int VideoHeight { get; init; }
    public double Mbps { get; init; }
}

/// <summary>
/// Il cuore del programma sul PC: accetta il Surface, cattura e codifica lo schermo,
/// riceve penna/touch/tasti e li inietta in Windows.
/// </summary>
public sealed class ServerHost : IDisposable
{
    public const string SettingsFile = "server.json";

    private readonly object _gate = new();
    private TcpListener? _listener;
    private UdpClient? _udp;
    private DiscoveryResponder? _discovery;
    private volatile bool _running;

    private Session? _session;
    private string? _pairingCode;
    private int _pairingAttempts;

    public ServerSettings Settings { get; }
    public List<DxgiMonitor> Monitors { get; private set; } = new();
    public ServerStatus Status { get; private set; } = ServerStatus.Starting;
    public string StatusDetail { get; private set; } = "";
    public string? ClientName => _session?.ClientName;
    public string LinkDescription => _session?.LinkDescription ?? "";
    public string? PairingCode => _pairingCode;
    public string? InjectorError { get; private set; }

    public event Action? Changed;
    public event Action<ServerStats>? StatsUpdated;
    /// <summary>Il Surface ha copiato qualcosa: la UI lo mette negli appunti del PC.</summary>
    public event Action<ClipboardKind, byte[]>? ClipboardReceived;

    /// <summary>Nome del monitor virtuale (Surface come secondo monitor), se acceso.</summary>
    public string? VirtualDevice { get; private set; }
    public bool VirtualBusy { get; private set; }
    public string VirtualStatus { get; private set; } = "";

    public ServerHost()
    {
        Settings = JsonStore.Load<ServerSettings>(SettingsFile);
        if (Settings.SettingsVersion < 3)
        {
            // Dalla 0.2 il video si adatta da solo: riparto dai nuovi valori automatici.
            Settings.Video = new EncoderOptions();
            Settings.SettingsVersion = 3;
        }
        JsonStore.Save(SettingsFile, Settings);
    }

    public void Start()
    {
        Win32Timer.Raise();
        try { Process.GetCurrentProcess().PriorityClass = ProcessPriorityClass.AboveNormal; } catch { }
        RefreshMonitors();
        FFmpegLoader.EnsureLoaded();
        if (VirtualDisplay.Supportato) Task.Run(() => VirtualDisplay.Detect()); // verifica del driver in anticipo (è lenta)
        try
        {
            _listener = new TcpListener(IPAddress.Any, Ports.Tcp);
            _listener.Start();
            _udp = new UdpClient(new IPEndPoint(IPAddress.Any, Ports.Input));
            _udp.Client.ReceiveBufferSize = 1 << 20;
            _udp.Client.ReceiveTimeout = 100;
            _discovery = new DiscoveryResponder(() => new DiscoveryReply
            {
                Id = Settings.ServerId,
                Name = Environment.MachineName,
                TcpPort = Ports.Tcp,
                Version = Ports.ProtocolVersion,
                Busy = _session != null,
            });
        }
        catch (Exception ex)
        {
            Log.Error("Avvio server", ex);
            SetStatus(ServerStatus.Error, Tr("Porta {0} occupata o bloccata: {1}", Ports.Tcp, ex.Message));
            return;
        }
        _running = true;
        new Thread(AcceptLoop) { IsBackground = true, Name = "S-DrawLink accept" }.Start();
        new Thread(InputLoop) { IsBackground = true, Name = "S-DrawLink input", Priority = ThreadPriority.Highest }.Start();
        SetStatus(ServerStatus.Waiting, "");
        Log.Info("Server in ascolto");
    }

    public void RefreshMonitors()
    {
        try { Monitors = DesktopDuplicator.EnumerateMonitors(); }
        catch (Exception ex) { Log.Error("Elenco monitor", ex); Monitors = new(); }
        if (Settings.MonitorIndex >= Monitors.Count) Settings.MonitorIndex = 0;
        RequestInjectorRetarget();
        Changed?.Invoke();
    }

    private void SetStatus(ServerStatus s, string detail)
    {
        Status = s;
        StatusDetail = detail;
        Changed?.Invoke();
    }

    public void SaveSettings() => JsonStore.Save(SettingsFile, Settings);

    /// <summary>Da chiamare dopo aver modificato le impostazioni dalla UI.</summary>
    public void ApplySettings()
    {
        SaveSettings();
        RequestInjectorRetarget();
        _session?.OnSettingsChanged();
    }

    public void SelectMonitor(int index)
    {
        if (index < 0 || index >= Monitors.Count) return;
        Settings.MonitorIndex = index;
        SaveSettings();
        RequestInjectorRetarget();
        _session?.OnMonitorChanged();
        Changed?.Invoke();
    }

    public void Disconnect() => _session?.Conn.Close("disconnesso dal PC");

    /// <summary>Invia al Surface il contenuto degli appunti del PC.</summary>
    public void SendClipboard(ClipboardKind kind, byte[] data)
    {
        if (!Settings.ClipboardSync || data.Length > 16 * 1024 * 1024) return;
        var s = _session;
        if (s == null || !s.IsAuthenticated) return;
        s.Conn.Send(new PacketWriter(MsgType.Clipboard).U8((byte)kind).Blob(data));
    }

    internal void OnClipboardFromClient(ClipboardKind kind, byte[] data)
    {
        if (Settings.ClipboardSync) ClipboardReceived?.Invoke(kind, data);
    }

    internal void Notify(string text) => _session?.Conn.Send(new PacketWriter(MsgType.Notice).Str(text));

    // ---------------- Surface come secondo monitor ----------------

    /// <summary>Accende o spegne il monitor virtuale (da UI del PC o dal Surface). Lavora in background.</summary>
    public void SetVirtualDisplay(bool on)
    {
        if (VirtualBusy || !VirtualDisplay.Supportato) return;
        VirtualBusy = true;
        Changed?.Invoke();
        Task.Run(() =>
        {
            try { if (on) TurnVirtualOn(); else TurnVirtualOff(); }
            catch (Exception ex) { Log.Error("Monitor virtuale", ex); VirtualStatus = "Errore: " + ex.Message; }
            finally { VirtualBusy = false; RefreshMonitors(); _session?.OnSettingsChanged(); }
        });
    }

    private void SetVirtualStatus(string text)
    {
        VirtualStatus = text;
        Log.Info("Monitor virtuale: " + text);
        Changed?.Invoke();
        Notify(text);
    }

    private void TurnVirtualOn()
    {
        var vdd = VirtualDisplay.Detect(force: true);
        if (!vdd.Usable)
        {
            SetVirtualStatus(vdd.Summary);
            return;
        }
        if (!VirtualDisplay.TasksReady)
        {
            SetVirtualStatus(Tr("Prima configurazione: conferma la richiesta di Windows sul PC."));
            if (!VirtualDisplay.Setup()) { SetVirtualStatus(Tr("Configurazione annullata.")); return; }
        }
        var s = _session;
        int w = s?.ClientScreenW > 0 ? s.ClientScreenW : 2880;
        int h = s?.ClientScreenH > 0 ? s.ClientScreenH : 1920;
        var before = DesktopDuplicator.EnumerateMonitors().Select(m => m.DeviceName).ToHashSet();
        SetVirtualStatus(Tr("Accensione del monitor virtuale {0}×{1}…", w, h));
        if (!VirtualDisplay.RequestOn(w, h, 60)) { SetVirtualStatus(Tr("Impossibile avviare il monitor virtuale.")); return; }

        // Attendo che Windows aggiunga il nuovo monitor.
        for (int i = 0; i < 40; i++)
        {
            Thread.Sleep(500);
            var now = DesktopDuplicator.EnumerateMonitors();
            var added = now.FirstOrDefault(m => !before.Contains(m.DeviceName));
            if (added == null) continue;
            VirtualDisplay.SetResolution(added.DeviceName, w, h);
            Thread.Sleep(800);
            VirtualDevice = added.DeviceName;
            RefreshMonitors();
            var mon = Monitors.FirstOrDefault(m => m.DeviceName == VirtualDevice);
            if (mon != null) SelectMonitor(mon.Index);
            SetVirtualStatus(Tr("Il Surface ora è un secondo monitor: trascinaci le finestre."));
            return;
        }
        SetVirtualStatus(Tr("Il monitor virtuale non è comparso. Controlla il driver in Gestione dispositivi."));
    }

    private void TurnVirtualOff()
    {
        if (VirtualDevice == null && !VirtualDisplay.TasksReady) return;
        // Torno al monitor principale prima di spegnere quello virtuale.
        SelectMonitor(0);
        VirtualDisplay.RequestOff();
        VirtualDevice = null;
        Thread.Sleep(1500);
        SetVirtualStatus(Tr("Monitor virtuale spento."));
    }

    public bool IsVirtual(DxgiMonitor m) => VirtualDevice != null && m.DeviceName == VirtualDevice;

    public void ForgetTrustedClients()
    {
        Settings.Trusted.Clear();
        SaveSettings();
    }

    // ---------------- Connessioni ----------------

    private void AcceptLoop()
    {
        while (_running)
        {
            TcpClient tcp;
            try { tcp = _listener!.AcceptTcpClient(); }
            catch { if (!_running) return; Thread.Sleep(100); continue; }

            var conn = new FramedConnection(tcp);
            lock (_gate)
            {
                if (_session != null)
                {
                    conn.Start();
                    conn.Send(new PacketWriter(MsgType.Rejected).Str(Tr("Il PC è già collegato a un altro dispositivo.")));
                    Thread.Sleep(200);
                    conn.Close("occupato");
                    continue;
                }
                _session = new Session(this, conn);
            }
            _session.Begin();
        }
    }

    internal void OnSessionEnded(Session s)
    {
        if (VirtualDevice != null && Settings.VirtualDisplayOffOnDisconnect) SetVirtualDisplay(false);
        lock (_gate) { if (_session == s) _session = null; }
        _pairingCode = null;
        SetStatus(ServerStatus.Waiting, "");
        StatsUpdated?.Invoke(new ServerStats());
    }

    internal bool CheckToken(Guid clientId, string token) =>
        Settings.Trusted.Any(t => t.ClientId == clientId && CryptographicOperations.FixedTimeEquals(
            System.Text.Encoding.UTF8.GetBytes(t.Token), System.Text.Encoding.UTF8.GetBytes(token)));

    internal string StartPairing(string clientName)
    {
        _pairingAttempts = 0;
        _pairingCode = RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("000000");
        SetStatus(ServerStatus.Pairing, clientName);
        return _pairingCode;
    }

    internal bool VerifyPairing(string code, out bool tooMany)
    {
        _pairingAttempts++;
        tooMany = _pairingAttempts >= 5;
        bool ok = _pairingCode != null && code.Replace(" ", "") == _pairingCode;
        if (ok || tooMany) _pairingCode = null;
        return ok;
    }

    internal string Trust(Guid clientId, string name)
    {
        string token = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
        Settings.Trusted.RemoveAll(t => t.ClientId == clientId);
        Settings.Trusted.Add(new TrustedClient { ClientId = clientId, Name = name, Token = token, PairedAt = DateTime.Now });
        SaveSettings();
        return token;
    }

    internal void OnConnected(Session s) => SetStatus(ServerStatus.Connected, s.ClientName);
    internal void PublishStats(ServerStats st) => StatsUpdated?.Invoke(st);
    internal void SetInjectorError(string? e) { InjectorError = e; Changed?.Invoke(); }

    // ---------------- Input UDP ----------------

    private void InputLoop()
    {
        var buf = new byte[1500];
        var contacts = new TouchContact[InputPacket.MaxTouch];
        EndPoint any = new IPEndPoint(IPAddress.Any, 0);
        double lastWatchdog = 0;
        while (_running)
        {
            var s = _session;
            int n = 0;
            try { n = _udp!.Client.ReceiveFrom(buf, ref any); }
            catch (SocketException) { }
            catch (ObjectDisposedException) { return; }

            if (_releaseRequested)
            {
                _releaseRequested = false;
                _injector?.ReleaseAll();
            }

            if (s != null && n > 0 && s.ValidateInput(buf.AsSpan(0, n), ((IPEndPoint)any).Address, out byte kind))
            {
                s.LastInputSeq = s.PendingSeq; // usato per misurare il ritardo penna → immagine sul Surface
                EnsureInjector();
                if (_injector != null)
                {
                    if (kind == InputPacket.KindPen && InputPacket.TryReadPen(buf.AsSpan(0, n), out var pen)) _injector.Pen(pen);
                    else if (kind == InputPacket.KindTouch)
                    {
                        int c = InputPacket.TryReadTouch(buf.AsSpan(0, n), contacts);
                        if (c > 0) _injector.Touch(contacts.AsSpan(0, c));
                    }
                }
            }

            if (Clock.Ms - lastWatchdog > 100)
            {
                _injector?.Watchdog();
                lastWatchdog = Clock.Ms;
            }
        }
        _injector?.Dispose();
        _injector = null;
    }

    // Usati solo dal thread di input.
    private PointerInjector? _injector;
    private volatile bool _injectorNeedsTarget = true;
    private volatile bool _releaseRequested;

    internal void RequestInjectorRelease() => _releaseRequested = true;
    internal void RequestInjectorRetarget() => _injectorNeedsTarget = true;

    private void EnsureInjector()
    {
        if (_injector == null)
        {
            _injector = new PointerInjector();
            SetInjectorError(_injector.Error);
            _injectorNeedsTarget = true;
        }
        if (_injectorNeedsTarget)
        {
            _injectorNeedsTarget = false;
            var mons = Monitors;
            int idx = Math.Clamp(Settings.MonitorIndex, 0, Math.Max(0, mons.Count - 1));
            if (mons.Count > 0)
            {
                _injector.Target = mons[idx].Bounds;
                _injector.VirtualOrigin = new Native.POINT(mons.Min(m => m.Bounds.Left), mons.Min(m => m.Bounds.Top));
                Log.Info($"Penna sul monitor {idx + 1}: {mons[idx].Bounds.Left},{mons[idx].Bounds.Top} {mons[idx].Width}x{mons[idx].Height}, origine desktop {_injector.VirtualOrigin.X},{_injector.VirtualOrigin.Y}");
            }
            _injector.Settings = Settings.Pen;
        }
    }

    public void Dispose()
    {
        _running = false;
        _session?.Conn.Close("S-DrawLink chiuso");
        try { _listener?.Stop(); } catch { }
        _udp?.Dispose();
        _discovery?.Dispose();
        Win32Timer.Restore();
    }

    // =====================================================================
    internal sealed class Session
    {
        private readonly ServerHost _host;
        public FramedConnection Conn { get; }
        public string ClientName { get; private set; } = "Surface";
        public string LinkDescription { get; private set; } = "";
        private Guid _clientId;
        private bool _authenticated;
        private ulong _sessionKey;
        private uint _lastSeq;
        private bool _hasSeq;

        private volatile bool _active = true;
        private volatile bool _monitorChanged = true;
        private volatile bool _encoderChanged = true;
        private volatile bool _keyRequested = true;


        // Statistiche
        private readonly Ema _rtt = new(0.2);
        private readonly Ema _clientDecode = new(0.2);
        private readonly Ema _encodeMs = new(0.1);
        private readonly RateCounter _fps = new();
        private long _bytesWindow;
        private double _bytesWindowStart = Clock.Ms;
        private double _mbps;
        private string _codec = "";
        private int _vw, _vh;
        private LinkKind _link = LinkKind.Other;
        public int ClientScreenW { get; private set; }
        public int ClientScreenH { get; private set; }
        public int ClientCores { get; private set; } = 4;
        public string ClientArch { get; private set; } = "";
        public bool ClientHwDecode { get; private set; }
        public bool IsAuthenticated => _authenticated;
        public uint PendingSeq;
        /// <summary>Ultimo input del Surface applicato (scritto dal thread di input).</summary>
        public volatile uint LastInputSeq;
        private uint _frameInputSeq;
        private bool _force420;
        private readonly Ema _reportedDecodeMs = new(0.3);
        private int _slowReports;
        private double _encoderOpenedAt;
        private readonly MouseInjector _mouse = new();

        public Session(ServerHost host, FramedConnection conn)
        {
            _host = host;
            Conn = conn;
        }

        public void Begin()
        {
            Conn.MessageReceived += OnMessage;
            Conn.Closed += _ => End();
            Conn.Start();
            var (kind, ifName, speed) = NetUtil.DescribeLocal(Conn.LocalEndPoint.Address);
            _link = kind;
            string kindText = kind switch { LinkKind.Cable => Tr("Cavo"), LinkKind.WiFi => "Wi-Fi", _ => Tr("Rete") };
            string speedText = speed >= 1_000_000_000 ? $"{speed / 1_000_000_000.0:0.#} Gbit/s" : speed > 0 ? $"{speed / 1_000_000} Mbit/s" : "";
            LinkDescription = string.Join(" · ", new[] { kindText, ifName, speedText }.Where(x => !string.IsNullOrEmpty(x)));
            Log.Info($"Nuova connessione da {Conn.RemoteEndPoint} ({LinkDescription})");
        }

        private void End()
        {
            if (!_active) return;
            _active = false;
            _host.RequestInjectorRelease();
            _host.OnSessionEnded(this);
        }

        private void OnMessage(MsgType type, ReadOnlySpan<byte> payload)
        {
            var r = new PacketReader(payload);
            if (!_authenticated && type is not (MsgType.Hello or MsgType.PairCode or MsgType.Ping)) return;
            switch (type)
            {
                case MsgType.Hello:
                {
                    ushort ver = r.U16();
                    _clientId = r.Guid();
                    string token = r.Str();
                    ClientName = r.Str();
                    if (ver != Ports.ProtocolVersion)
                    {
                        Conn.Send(new PacketWriter(MsgType.Rejected).Str(Tr("Versioni di S-DrawLink diverse su PC e Surface: aggiorna entrambi.")));
                        return;
                    }
                    ClientScreenW = r.I32();
                    ClientScreenH = r.I32();
                    ClientCores = r.I32();
                    ClientArch = r.Str();
                    ClientHwDecode = r.Bool();
                    Log.Info($"Surface: schermo {ClientScreenW}x{ClientScreenH}, {ClientCores} core, {ClientArch}");
                    if (token.Length > 0 && _host.CheckToken(_clientId, token)) Accept(token);
                    else
                    {
                        _host.StartPairing(ClientName);
                        Conn.Send(new PacketWriter(MsgType.PairRequired));
                    }
                    break;
                }
                case MsgType.PairCode:
                {
                    string code = r.Str();
                    if (_host.VerifyPairing(code, out bool tooMany)) Accept(_host.Trust(_clientId, ClientName));
                    else if (tooMany)
                    {
                        Conn.Send(new PacketWriter(MsgType.Rejected).Str(Tr("Troppi tentativi errati. Riprova la connessione.")));
                        Conn.Close("abbinamento fallito");
                    }
                    else Conn.Send(new PacketWriter(MsgType.PairRequired).Str(Tr("Codice errato")));
                    break;
                }
                case MsgType.Ping:
                    Conn.Send(new PacketWriter(MsgType.Pong).F64(r.F64()).F64(Clock.Ms));
                    break;
                case MsgType.SelectMonitor:
                    _host.SelectMonitor(r.I32());
                    break;
                case MsgType.RequestKeyframe:
                    _keyRequested = true;
                    break;
                case MsgType.Key:
                    KeyboardInjector.Key(r.U16(), r.Bool());
                    break;
                case MsgType.Shortcut:
                    switch ((ShortcutKind)r.U8())
                    {
                        case ShortcutKind.Undo: KeyboardInjector.Tap(KeyboardInjector.VK_CONTROL, KeyboardInjector.VK_Z); break;
                        case ShortcutKind.Redo: KeyboardInjector.Tap(KeyboardInjector.VK_CONTROL, KeyboardInjector.VK_Y); break;
                    }
                    break;
                case MsgType.DecoderReport:
                {
                    bool hw = r.Bool();
                    float ms = r.F32();
                    // I primi secondi non contano: apertura del decoder e primo fotogramma chiave falsano la misura.
                    if (ms > 0 && Clock.Ms - _encoderOpenedAt > 5000)
                    {
                        _reportedDecodeMs.Add(ms);
                        _slowReports = ms > 11 ? _slowReports + 1 : 0;
                    }
                    // Priorità automatica: se il Surface fatica davvero (più rilevazioni di fila) a decodificare il 4:4:4,
                    // passo al 4:2:0 con la GPU.
                    if (_host.Settings.Video.Priority == "auto" && _codec.Contains("4:4:4") && !_force420
                        && ClientHwDecode && _slowReports >= 3)
                    {
                        _force420 = true;
                        _encoderChanged = true;
                        Log.Info($"Decodifica 4:4:4 lenta sul Surface ({_reportedDecodeMs.Value:0.0} ms): passo al 4:2:0 con decodifica GPU");
                        _host.Notify(Tr("Per ridurre il ritardo passo alla decodifica con la GPU del Surface."));
                    }
                    break;
                }
                case MsgType.Mouse:
                {
                    var a = (MouseAction)r.U8();
                    ushort x = r.U16(), y = r.U16();
                    int v = r.I32();
                    var mons = _host.Monitors;
                    if (mons.Count == 0) break;
                    var mon = mons[Math.Clamp(_host.Settings.MonitorIndex, 0, mons.Count - 1)];
                    _mouse.Target = mon.Bounds;
                    _mouse.Virtual = new Native.RECT
                    {
                        Left = mons.Min(m => m.Bounds.Left), Top = mons.Min(m => m.Bounds.Top),
                        Right = mons.Max(m => m.Bounds.Right), Bottom = mons.Max(m => m.Bounds.Bottom),
                    };
                    _mouse.Do(a, x, y, v);
                    break;
                }
                case MsgType.Clipboard:
                {
                    var kind = (ClipboardKind)r.U8();
                    _host.OnClipboardFromClient(kind, r.Blob().ToArray());
                    break;
                }
                case MsgType.VirtualDisplay:
                    _host.SetVirtualDisplay(r.Bool());
                    break;
                case MsgType.Stats:
                    _rtt.Add(r.F32());
                    _clientDecode.Add(r.F32());
                    break;
            }
        }

        private void Accept(string token)
        {
            _authenticated = true;
            _sessionKey = BitConverter.ToUInt64(RandomNumberGenerator.GetBytes(8));
            Conn.Send(new PacketWriter(MsgType.Welcome)
                .Str(token).U64(_sessionKey).U16(Ports.Input).Str(Environment.MachineName).Str(_host.Settings.ServerId));
            SendMonitorList();
            SendSettings();
            _host.OnConnected(this);
            new Thread(CaptureLoop) { IsBackground = true, Name = "S-DrawLink capture", Priority = ThreadPriority.Highest }.Start();
            Log.Info($"Sessione avviata con {ClientName}");
        }

        private void SendMonitorList()
        {
            var w = new PacketWriter(MsgType.MonitorList).I32(_host.Settings.MonitorIndex).I32(_host.Monitors.Count);
            foreach (var m in _host.Monitors)
                w.I32(m.Index).Str(_host.IsVirtual(m) ? Tr("Surface · monitor virtuale") : m.Label).I32(m.Width).I32(m.Height).Bool(m.Primary);
            Conn.Send(w);
        }

        private void SendSettings()
        {
            var p = _host.Settings.Pen;
            var o = PenOptions.None;
            if (p.Pressure) o |= PenOptions.Pressure;
            if (p.Tilt) o |= PenOptions.Tilt;
            if (p.Hover) o |= PenOptions.Hover;
            if (p.PalmRejection) o |= PenOptions.PalmRejection;
            if (_host.Settings.ClipboardSync) o |= PenOptions.Clipboard;
            if (!VirtualDisplay.Supportato) o |= PenOptions.VirtualDisplayUnsupported;
            else if (VirtualDisplay.DriverInstalled) o |= PenOptions.VirtualDisplayAvailable;
            if (_host.VirtualDevice != null) o |= PenOptions.VirtualDisplayOn;
            Conn.Send(new PacketWriter(MsgType.Settings).U32((uint)o));
        }

        public void OnSettingsChanged()
        {
            _encoderChanged = true;
            _host.RequestInjectorRetarget();
            if (_authenticated) SendSettings();
        }

        public void OnMonitorChanged()
        {
            _monitorChanged = true;
            _host.RequestInjectorRetarget();
            if (_authenticated) SendMonitorList();
        }

        // ---------- Input (thread UDP) ----------

        /// <summary>Accetta solo pacchetti del Surface collegato, con la chiave di sessione giusta e in ordine.</summary>
        public bool ValidateInput(ReadOnlySpan<byte> data, IPAddress from, out byte kind)
        {
            kind = 0;
            if (!_authenticated || !_active) return false;
            if (!from.Equals(Conn.RemoteEndPoint.Address)) return false;
            if (!InputPacket.TryReadHeader(data, out ulong key, out uint seq, out kind) || key != _sessionKey) return false;
            if (_hasSeq && (int)(seq - _lastSeq) <= 0) return false; // duplicato o in ritardo
            _lastSeq = seq; _hasSeq = true;
            PendingSeq = seq;
            return true;
        }

        // ---------- Cattura e codifica ----------

        /// <summary>Tetto di banda iniziale in base al collegamento (se l'utente non l'ha fissato).</summary>
        private int BaseCapMbps()
        {
            int manual = _host.Settings.Video.BitrateMbps;
            if (manual > 0) return manual;
            return _link switch
            {
                LinkKind.Cable => 150,
                LinkKind.WiFi => 40,
                _ => 60,
            };
        }

        /// <summary>
        /// Sceglie tra nitidezza (4:4:4, decodifica col processore del Surface) e latenza
        /// (4:2:0, decodifica con la GPU del Surface, HEVC se disponibile).
        /// </summary>
        private EncoderRequest BuildRequest(EncoderOptions opt)
        {
            bool prefer444 = opt.Priority switch
            {
                "quality" => true,
                "latency" => false,
                _ => !_force420 && (ClientCores >= 8 || !ClientHwDecode),
            };
            return new EncoderRequest(prefer444, ClientHwDecode);
        }

        private void CaptureLoop()
        {
            DesktopDuplicator? dup = null;
            VideoEncoder? enc = null;
            bool dirty = false;
            double lastEncode = 0;
            int lastCx = -1, lastCy = -1;
            bool lastCv = false;
            double lastStats = Clock.Ms;

            // Rifinitura: quando lo schermo resta fermo, rimando la stessa immagine per portarla alla qualità piena.
            double lastChange = 0;
            int refinePasses = 0;
            bool refineKeySent = true;

            // Banda adattiva: se la rete non tiene il passo abbasso il tetto, se resta libera lo rialzo.
            int capMbps = BaseCapMbps();
            int congested = 0, sent = 0;
            double windowStart = Clock.Ms, lastCapChange = Clock.Ms;

            try
            {
                while (_active)
                {
                    var opt = _host.Settings.Video;
                    double interval = 1000.0 / Math.Max(10, opt.MaxFps);

                    if (_monitorChanged || dup == null)
                    {
                        _monitorChanged = false;
                        dup?.Dispose(); dup = null;
                        enc?.Dispose(); enc = null;
                        var mons = _host.Monitors;
                        if (mons.Count == 0) { _host.RefreshMonitors(); mons = _host.Monitors; }
                        if (mons.Count == 0) { Thread.Sleep(500); continue; }
                        var mon = mons[Math.Clamp(_host.Settings.MonitorIndex, 0, mons.Count - 1)];
                        try { dup = new DesktopDuplicator(mon); }
                        catch (Exception ex)
                        {
                            Log.Warn($"Cattura non disponibile ({ex.Message}), nuovo tentativo…");
                            Thread.Sleep(500);
                            _host.RefreshMonitors();
                            _monitorChanged = true;
                            continue;
                        }
                        if (mon.Rotation is 2 or 3 or 4) Log.Warn("Monitor ruotato: l'immagine sul Surface non sarà ruotata in questa versione.");
                        _keyRequested = true;
                        _encoderChanged = true;
                    }

                    if (_encoderChanged || enc == null)
                    {
                        if (_encoderChanged) capMbps = BaseCapMbps();
                        _encoderChanged = false;
                        enc?.Dispose();
                        var (tw, th) = VideoEncoder.TargetSize(dup.Width, dup.Height, opt.MaxWidth, ClientScreenW, ClientScreenH);
                        enc = VideoEncoder.Create(dup.Width, dup.Height, tw, th, capMbps, opt, BuildRequest(opt));
                        if (enc == null)
                        {
                            Conn.Send(new PacketWriter(MsgType.Rejected).Str(FFmpegLoader.Error ?? Tr("Nessun codificatore video disponibile sul PC.")));
                            Conn.Close("encoder non disponibile");
                            return;
                        }
                        _codec = enc.Label; _vw = enc.Width; _vh = enc.Height;
                        _encoderOpenedAt = Clock.Ms;
                        _slowReports = 0;
                        _reportedDecodeMs.Reset();
                        Conn.Send(new PacketWriter(MsgType.VideoFormat).Str(enc.Name).I32(enc.Width).I32(enc.Height)
                            .I32(dup.Width).I32(dup.Height).Bool(enc.Full444).I32(capMbps));
                        _keyRequested = true;
                    }

                    double now = Clock.Ms;
                    double sinceEncode = now - lastEncode;
                    int wait = dirty ? Math.Max(0, (int)(interval - sinceEncode)) : (int)Math.Min(interval, 20);
                    var res = dup.Acquire(Math.Clamp(wait, 0, 50));
                    if (res == CaptureResult.NewFrame)
                    {
                        dirty = true;
                        lastChange = Clock.Ms;
                        _frameInputSeq = LastInputSeq;
                        refinePasses = 0;
                        refineKeySent = false;
                    }
                    else if (res == CaptureResult.AccessLost || res == CaptureResult.Error)
                    {
                        // Cambio risoluzione, desktop protetto (UAC), ecc.: ricreo la cattura.
                        Thread.Sleep(res == CaptureResult.Error ? 200 : 50);
                        _host.RefreshMonitors();
                        _monitorChanged = true;
                        continue;
                    }

                    if (_keyRequested && dup.HasImage)
                    {
                        _keyRequested = false;
                        enc.ForceKeyframe();
                        dirty = true;
                    }

                    now = Clock.Ms;
                    bool cursorChanged = dup.CursorX != lastCx || dup.CursorY != lastCy || dup.CursorVisible != lastCv;
                    bool canSend = Conn.PendingVideoFrames < 2;
                    bool due = now - lastEncode >= interval - 0.5;

                    // Rifinitura a schermo fermo: due passaggi rapidi, poi un fotogramma chiave pulito dopo ~1 s.
                    bool refine = false;
                    if (!dirty && dup.HasImage && canSend && lastChange > 0)
                    {
                        double idle = now - lastChange;
                        if (refinePasses < 2 && idle >= 120 + refinePasses * 60 && now - lastEncode >= 50) { refine = true; refinePasses++; }
                        else if (!refineKeySent && idle >= 900) { refine = true; refineKeySent = true; enc.ForceKeyframe(); }
                    }

                    if (dirty && !canSend && due) congested++;

                    if ((dirty && canSend && due) || refine)
                    {
                        double captureMs = Clock.Ms;
                        List<EncodedPacket>? packets = null;
                        var encoder = enc;
                        dup.WithPixels((ptr, pitch) =>
                        {
                            unsafe { packets = encoder.Encode((byte*)ptr, pitch, captureMs); }
                        });
                        lastEncode = Clock.Ms;
                        dirty = false;
                        sent++;
                        foreach (var pk in packets!)
                        {
                            _encodeMs.Add(pk.EncodeMs);
                            SendFrame(dup, pk.Data, pk.Key, captureMs, (float)pk.EncodeMs);
                            _fps.Tick();
                            _bytesWindow += pk.Data.Length;
                        }
                        lastCx = dup.CursorX; lastCy = dup.CursorY; lastCv = dup.CursorVisible;
                    }
                    else if (cursorChanged && canSend)
                    {
                        // Solo il cursore si è mosso: mando la posizione senza immagine.
                        SendFrame(dup, Array.Empty<byte>(), false, Clock.Ms, 0);
                        lastCx = dup.CursorX; lastCy = dup.CursorY; lastCv = dup.CursorVisible;
                    }

                    // Valutazione della banda ogni 2 secondi.
                    if (Clock.Ms - windowStart >= 2000)
                    {
                        int total = sent + congested;
                        double ratio = total > 0 ? congested / (double)total : 0;
                        int baseCap = BaseCapMbps();
                        int newCap = capMbps;
                        if (ratio > 0.25 && capMbps > 8) newCap = Math.Max(8, (int)(capMbps * 0.7));
                        else if (ratio < 0.02 && capMbps < baseCap && Clock.Ms - lastCapChange > 10000) newCap = Math.Min(baseCap, (int)(capMbps * 1.3) + 1);
                        if (newCap != capMbps)
                        {
                            Log.Info($"Banda adattata: {capMbps} → {newCap} Mbit/s (fotogrammi in attesa {ratio:P0})");
                            capMbps = newCap;
                            lastCapChange = Clock.Ms;
                            enc.Dispose();
                            enc = null; // riaperto al giro successivo con il nuovo tetto
                        }
                        sent = 0; congested = 0; windowStart = Clock.Ms;
                    }

                    if (Clock.Ms - lastStats > 500)
                    {
                        double el = Clock.Ms - _bytesWindowStart;
                        if (el > 1000) { _mbps = _bytesWindow * 8 / el / 1000.0; _bytesWindow = 0; _bytesWindowStart = Clock.Ms; }
                        _fps.Decay();
                        lastStats = Clock.Ms;
                        _host.PublishStats(new ServerStats
                        {
                            PenLatencyMs = _rtt.Value / 2,
                            VideoLatencyMs = _encodeMs.Value + _rtt.Value / 2 + _clientDecode.Value,
                            Fps = _fps.PerSecond,
                            Codec = _codec,
                            VideoWidth = _vw,
                            VideoHeight = _vh,
                            Mbps = _mbps,
                        });
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Error("Ciclo di cattura", ex);
                Conn.Close("errore di cattura: " + ex.Message);
            }
            finally
            {
                enc?.Dispose();
                dup?.Dispose();
            }
        }

        private void SendFrame(DesktopDuplicator dup, byte[] data, bool key, double captureMs, float encodeMs)
        {
            ushort cx = (ushort)Math.Clamp(dup.CursorX * 65535.0 / Math.Max(1, dup.Width - 1), 0, 65535);
            ushort cy = (ushort)Math.Clamp(dup.CursorY * 65535.0 / Math.Max(1, dup.Height - 1), 0, 65535);
            var w = new PacketWriter(MsgType.VideoFrame)
                .U8((byte)(key ? 1 : 0)).F64(captureMs).F32(encodeMs)
                .U16(cx).U16(cy).Bool(dup.CursorVisible)
                .U32(_frameInputSeq)
                .Blob(data);
            Conn.SendVideo(w);
        }
    }
}

/// <summary>Risoluzione del timer di sistema a 1 ms (attese più precise = meno latenza).</summary>
internal static class Win32Timer
{
    private static bool _raised;
    public static void Raise() { if (!_raised) { Native.Win32.timeBeginPeriod(1); _raised = true; } }
    public static void Restore() { if (_raised) { Native.Win32.timeEndPeriod(1); _raised = false; } }
}
