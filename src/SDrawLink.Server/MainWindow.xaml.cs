using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using SDrawLink.Common;
using SDrawLink.Net;
using SDrawLink.Protocol;
using SDrawLink.Server;
using SDrawLink.Ui;
using static SDrawLink.Common.Lingua;

namespace SDrawLink.ServerApp;

public partial class MainWindow : Window
{
    private readonly ServerHost _host = new();
    private readonly Tray _tray = new();
    private bool _loading;
    private bool _exiting;
    private bool _trayHintShown;
    private ServerStatus _lastStatus = ServerStatus.Starting;

    public MainWindow()
    {
        InitializeComponent();
        Traduttore.Collega(this, RefreshTexts);
        KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.F1) FinestraGuida.Mostra(this); };
        if (Pacchetto.DalloStore)
        {
            // versione dello Store: le regole del firewall sono dichiarate nel pacchetto
            FirewallButton.Visibility = Visibility.Collapsed;
            FirewallHint.Visibility = Visibility.Collapsed;
        }
        if (!SDrawLink.Server.VirtualDisplay.Supportato)
        {
            VirtualRow.Visibility = Visibility.Collapsed;
            VirtualCard.Visibility = Visibility.Collapsed;
        }
        StateChanged += (_, _) => Root.Margin = WindowState == WindowState.Maximized ? new Thickness(7) : new Thickness(0);
        Closing += OnClosing;

        _tray.OpenRequested += () => Dispatcher.InvokeAsync(ShowFromTray);
        _tray.DisconnectRequested += () => _host.Disconnect();
        _tray.ExitRequested += () => Dispatcher.InvokeAsync(ExitApp);
        _tray.GuideRequested += () => Dispatcher.InvokeAsync(() => FinestraGuida.Mostra(IsVisible ? this : null));

        // Il server parte subito, anche se la finestra resta nascosta (avvio in background).
        StartHost();
    }

    /// <summary>Mostra la finestra (dall'icona, da una seconda apertura o all'avvio normale).</summary>
    public void ShowFromTray()
    {
        Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
    }

    private void OnClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (_exiting || !_host.Settings.CloseToTray)
        {
            if (!_exiting) { e.Cancel = true; ExitApp(); }
            return;
        }
        e.Cancel = true;
        Hide();
        if (!_trayHintShown)
        {
            _trayHintShown = true;
            _tray.Notify(Tr("S-DrawLink è ancora attivo"), Tr("Il Surface può collegarsi in qualsiasi momento. Per uscire: tasto destro sull'icona › Esci."));
        }
    }

    private void ExitApp()
    {
        if (_exiting) return;
        _exiting = true;
        _tray.Dispose();
        _host.Dispose();
        Close();
        Application.Current.Shutdown();
    }

    private void StartHost()
    {
        AutoStart.Refresh();
        _host.Changed += () => Dispatcher.InvokeAsync(RefreshStatus);
        _host.StatsUpdated += st => Dispatcher.InvokeAsync(() => ShowStats(st));
        _host.ClipboardReceived += (k, d) => Dispatcher.InvokeAsync(() =>
        {
            _lastClipboardHash = ClipboardSync.Hash(d);
            ClipboardSync.Write(k, d);
        });
        _host.Start();
        StartClipboardListener();

        LoadSettingsIntoUi();
        RefreshTexts();
    }

    /// <summary>Testi scritti dal codice: si riscrivono anche quando cambia la lingua.</summary>
    private void RefreshTexts()
    {
        ShortcutList.ItemsSource = new List<Tuple<string, string>>
        {
            Tuple.Create(Tr("Penna / Penna + dita"), Tr("Solo penna: le dita non agiscono sul PC (puoi appoggiare la mano). Penna + dita: la penna scrive, le dita toccano, zoomano e spostano.")),
            Tuple.Create(Tr("Annulla"), Tr("Invia Ctrl+Z al programma in primo piano sul PC.")),
            Tuple.Create(Tr("Ripeti"), Tr("Invia Ctrl+Y.")),
            Tuple.Create("Ctrl · Shift · Alt", Tr("Tasti \"bloccabili\": tocca per tenerli premuti mentre disegni (es. Shift per linee dritte), tocca di nuovo per rilasciarli.")),
            Tuple.Create(Tr("Tastiera"), Tr("Apre la tastiera del Surface: i tasti premuti arrivano al PC. Funziona anche la Type Cover.")),
            Tuple.Create(Tr("Monitor"), Tr("Sceglie quale monitor del PC vedere e controllare.")),
            Tuple.Create(Tr("Tasto della penna"), Tr("Il pulsante laterale e la gomma della penna arrivano al PC come su una tavoletta vera.")),
        };
        VersionText.Text = Tr("Versione {0} · lato PC", typeof(MainWindow).Assembly.GetName().Version?.ToString(3)) + (Pacchetto.DalloStore ? " · Microsoft Store" : "");
        CurveValue.Text = CurveLabel(CurveSlider.Value);
        _tray.Retranslate();
        RefreshNetworkInfo();
        RefreshStatus();
        if (_vdd != null) DriverStatusText.Text = _vdd.Summary;
    }

    private void Guide_Click(object sender, RoutedEventArgs e) => FinestraGuida.Mostra(this);

    private void Language_Click(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        _host.Settings.Language = CheckedTag(LanguageChoices) ?? "auto";
        _host.SaveSettings();
        Lingua.Imposta(_host.Settings.Language);
    }

    // ---------------- Barra del titolo ----------------
    private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void Maximize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    // ---------------- Navigazione ----------------
    private void Nav_Checked(object sender, RoutedEventArgs e)
    {
        if (PageConnection == null) return; // durante InitializeComponent
        PageConnection.Visibility = NavConnection.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PageScreen.Visibility = NavScreen.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PagePen.Visibility = NavPen.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PageShortcuts.Visibility = NavShortcuts.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PageInfo.Visibility = NavInfo.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        if (NavInfo.IsChecked == true) RefreshNetworkInfo();
    }

    // ---------------- Stato ----------------
    private void RefreshStatus()
    {
        var accentText = (Brush)FindResource("AccentPressed");
        switch (_host.Status)
        {
            case ServerStatus.Connected:
                StatusDot.Fill = (Brush)FindResource("Success");
                StatusText.Text = Tr("Connesso");
                StatusText.Foreground = (Brush)FindResource("SuccessText");
                StatusTitle.Text = _host.ClientName ?? "Surface";
                StatusDetail.Text = _host.LinkDescription;
                DisconnectButton.Visibility = Visibility.Visible;
                break;
            case ServerStatus.Pairing:
                StatusDot.Fill = (Brush)FindResource("Accent");
                StatusText.Text = Tr("Abbinamento");
                StatusText.Foreground = accentText;
                StatusTitle.Text = Tr("{0} chiede di collegarsi", _host.StatusDetail);
                StatusDetail.Text = Tr("Conferma inserendo sul Surface il codice qui sotto.");
                DisconnectButton.Visibility = Visibility.Visible;
                break;
            case ServerStatus.Error:
                StatusDot.Fill = (Brush)FindResource("Danger");
                StatusText.Text = Tr("Errore");
                StatusText.Foreground = (Brush)FindResource("DangerText");
                StatusTitle.Text = Tr("S-DrawLink non riesce ad avviarsi");
                StatusDetail.Text = _host.StatusDetail;
                DisconnectButton.Visibility = Visibility.Collapsed;
                break;
            default:
                StatusDot.Fill = (Brush)FindResource("Warning");
                StatusText.Text = Tr("In attesa del Surface");
                StatusText.Foreground = (Brush)FindResource("WarningText");
                StatusTitle.Text = Tr("Apri S-DrawLink sul Surface");
                StatusDetail.Text = Tr("Collega il Surface con il cavo o alla stessa rete Wi-Fi: questo PC comparirà nell'elenco.");
                DisconnectButton.Visibility = Visibility.Collapsed;
                break;
        }

        string? code = _host.PairingCode;
        PairingCard.Visibility = code != null ? Visibility.Visible : Visibility.Collapsed;
        if (code != null)
        {
            PairingCodeText.Text = $"{code[..3]} {code[3..]}";
            bool wasHidden = !IsVisible;
            ShowFromTray();
            if (wasHidden || _lastStatus != ServerStatus.Pairing) _tray.Notify(Tr("Richiesta di abbinamento"), Tr("Codice: {0}", $"{code[..3]} {code[3..]}"));
        }
        _lastStatus = _host.Status;
        _tray.Update(_host.Status switch
        {
            ServerStatus.Connected => Tr("connesso a {0}", _host.ClientName ?? "Surface"),
            ServerStatus.Pairing => Tr("abbinamento in corso"),
            ServerStatus.Error => Tr("errore"),
            _ => Tr("in attesa del Surface"),
        }, _host.Status is ServerStatus.Connected or ServerStatus.Pairing);

        string? err = _host.InjectorError;
        ErrorCard.Visibility = err != null ? Visibility.Visible : Visibility.Collapsed;
        ErrorText.Text = err ?? "";

        bool vOn = _host.VirtualDevice != null;
        VirtualButton.Content = _host.VirtualBusy ? Tr("Attendi…") : vOn ? Tr("Spegni il monitor virtuale") : Tr("Usa il Surface come secondo monitor");
        VirtualButton.IsEnabled = !_host.VirtualBusy;
        VirtualStatusText.Text = !string.IsNullOrEmpty(_host.VirtualStatus) ? _host.VirtualStatus
            : _vdd == null ? Tr("Verifica del driver del monitor virtuale…")
            : _vdd.Usable ? Tr("Estende il desktop sul Surface invece di replicare un monitor.")
            : _vdd.Summary;

        DrawMonitors();
    }

    private void Virtual_Click(object sender, RoutedEventArgs e) => _host.SetVirtualDisplay(_host.VirtualDevice == null);

    private SDrawLink.Server.VirtualDisplay.Info? _vdd;

    /// <summary>Verifica il driver in background (interroga Windows, ~1 s) e aggiorna la pagina.</summary>
    private void RefreshDriverStatus(bool force = false)
    {
        if (!SDrawLink.Server.VirtualDisplay.Supportato) return;
        DriverStatusText.Text = Tr("Verifica in corso…");
        DriverStatusText.Foreground = (Brush)FindResource("TextSecondary");
        Task.Run(() => SDrawLink.Server.VirtualDisplay.Detect(force)).ContinueWith(t => Dispatcher.InvokeAsync(() =>
        {
            _vdd = t.IsCompletedSuccessfully ? t.Result : null;
            bool ok = _vdd?.Usable == true;
            DriverStatusText.Text = _vdd?.Summary ?? Tr("Verifica non riuscita.");
            DriverStatusText.Foreground = (Brush)FindResource(ok ? "SuccessText" : "WarningText");
            InstallDriverButton.Visibility = _vdd?.DeviceFound == true ? Visibility.Collapsed : Visibility.Visible;
            RefreshStatus();
        }));
    }

    private void InstallDriver_Click(object sender, RoutedEventArgs e)
    {
        SDrawLink.Server.VirtualDisplay.InstallDriver();
        MessageBox.Show(this, Tr("Si apre una finestra con l'installazione del Virtual Display Driver (winget). Conferma le richieste di Windows. Se si apre il programma \"Virtual Driver Control\", premi lì \"Install Driver\". Poi torna qui e premi \"Verifica di nuovo\"."),
            "S-DrawLink", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void CheckDriver_Click(object sender, RoutedEventArgs e) => RefreshDriverStatus(force: true);

    // ---------------- Appunti condivisi ----------------

    [DllImport("user32.dll", SetLastError = true)] private static extern bool AddClipboardFormatListener(IntPtr hwnd);
    private int _lastClipboardHash;

    private void StartClipboardListener()
    {
        var helper = new WindowInteropHelper(this);
        helper.EnsureHandle(); // la finestra può essere nascosta (avvio in background)
        var src = HwndSource.FromHwnd(helper.Handle);
        if (src == null) return;
        src.AddHook((IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled) =>
        {
            if (msg == 0x031D) // WM_CLIPBOARDUPDATE
                Dispatcher.InvokeAsync(() =>
                {
                    if (!_host.Settings.ClipboardSync || _host.Status != ServerStatus.Connected) return;
                    var item = ClipboardSync.Read();
                    if (item == null) return;
                    int hash = ClipboardSync.Hash(item.Value.Data);
                    if (hash == _lastClipboardHash) return; // appena arrivato dal Surface
                    _lastClipboardHash = hash;
                    _host.SendClipboard(item.Value.Kind, item.Value.Data);
                }, DispatcherPriority.Background);
            return IntPtr.Zero;
        });
        AddClipboardFormatListener(helper.Handle);
    }

    private void ShowStats(ServerStats st)
    {
        bool live = _host.Status == ServerStatus.Connected;
        StatPen.Text = live && st.PenLatencyMs > 0 ? Fmt(st.PenLatencyMs) : "–";
        StatVideo.Text = live && st.VideoLatencyMs > 0 ? Fmt(st.VideoLatencyMs) : "–";
        StatFps.Text = live ? Math.Round(st.Fps).ToString() : "–";
        if (string.IsNullOrEmpty(st.Codec)) { StatCodec.Text = "–"; StatCodecDetail.Text = ""; }
        else
        {
            // st.Codec = "<encoder> <4:4:4|4:2:0>"
            var parts = st.Codec.Split(' ');
            StatCodec.Text = parts.Length > 1 ? parts[1] : "H.264";
            StatCodecDetail.Text = $" {CodecLabel(parts[0])} · {st.VideoWidth}×{st.VideoHeight}";
        }
    }

    private static string Fmt(double ms) => ms < 10 ? ms.ToString("0.0") : Math.Round(ms).ToString();

    private static string CodecLabel(string name) => name switch
    {
        "h264_nvenc" => "NVENC",
        "h264_qsv" => "Intel",
        "h264_amf" => "AMD",
        "h264_mf" => "Windows",
        "libx264" => "software",
        _ => name,
    };

    private void Disconnect_Click(object sender, RoutedEventArgs e) => _host.Disconnect();

    // ---------------- Monitor ----------------
    private void MonitorCanvas_SizeChanged(object sender, SizeChangedEventArgs e) => DrawMonitors();

    /// <summary>Disegna i monitor nella loro disposizione reale, in scala; quello condiviso è evidenziato.</summary>
    private void DrawMonitors()
    {
        MonitorCanvas.Children.Clear();
        var mons = _host.Monitors;
        if (mons.Count == 0 || MonitorCanvas.ActualWidth < 10) return;

        int minX = mons.Min(m => m.Bounds.Left), minY = mons.Min(m => m.Bounds.Top);
        int maxX = mons.Max(m => m.Bounds.Right), maxY = mons.Max(m => m.Bounds.Bottom);
        double pad = 20;
        double scale = Math.Min((MonitorCanvas.ActualWidth - pad * 2) / (maxX - minX), (MonitorCanvas.ActualHeight - pad * 2) / (maxY - minY));
        double offX = (MonitorCanvas.ActualWidth - (maxX - minX) * scale) / 2;
        double offY = (MonitorCanvas.ActualHeight - (maxY - minY) * scale) / 2;

        var accent = (Brush)FindResource("Accent");
        foreach (var m in mons)
        {
            bool sel = m.Index == _host.Settings.MonitorIndex;
            var label = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            label.Children.Add(new TextBlock
            {
                Text = (m.Index + 1).ToString(),
                FontFamily = (FontFamily)FindResource("DisplayFont"),
                FontSize = 26, FontWeight = FontWeights.Bold,
                Foreground = sel ? accent : (Brush)FindResource("TextMuted"),
                HorizontalAlignment = HorizontalAlignment.Center,
            });
            label.Children.Add(new TextBlock
            {
                Text = (_host.IsVirtual(m) ? "Surface · " : m.Primary ? Tr("Principale") + " · " : "") + $"{m.Width}×{m.Height}",
                FontSize = 12,
                Foreground = sel ? (Brush)FindResource("AccentPressed") : (Brush)FindResource("TextSecondary"),
                HorizontalAlignment = HorizontalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
            var btn = new Button
            {
                Width = Math.Max(40, m.Width * scale - 8),
                Height = Math.Max(30, m.Height * scale - 8),
                Cursor = System.Windows.Input.Cursors.Hand,
                ToolTip = Tr("Condividi il monitor {0}", m.Index + 1),
                Tag = m.Index,
                Template = MonitorTemplate(sel),
                Content = label,
            };
            btn.Click += (s, _) => _host.SelectMonitor((int)((Button)s).Tag);
            Canvas.SetLeft(btn, offX + (m.Bounds.Left - minX) * scale + 4);
            Canvas.SetTop(btn, offY + (m.Bounds.Top - minY) * scale + 4);
            MonitorCanvas.Children.Add(btn);
        }
    }

    private ControlTemplate MonitorTemplate(bool selected)
    {
        var border = new FrameworkElementFactory(typeof(Border));
        border.SetValue(Border.CornerRadiusProperty, new CornerRadius(8));
        border.SetValue(Border.BackgroundProperty, selected ? FindResource("AccentSofter") : FindResource("Surface"));
        border.SetValue(Border.BorderBrushProperty, selected ? FindResource("Accent") : FindResource("BorderStrong"));
        border.SetValue(Border.BorderThicknessProperty, new Thickness(selected ? 2 : 1));
        var cp = new FrameworkElementFactory(typeof(ContentPresenter));
        border.AppendChild(cp);
        return new ControlTemplate(typeof(Button)) { VisualTree = border };
    }

    // ---------------- Impostazioni ----------------
    private void LoadSettingsIntoUi()
    {
        _loading = true;
        var s = _host.Settings;
        SelectByTag(EncoderChoices, s.Video.Encoder);
        SelectByTag(FpsChoices, s.Video.MaxFps.ToString());
        SelectByTag(ResChoices, s.Video.MaxWidth.ToString());
        SelectByTag(ChromaChoices, s.Video.Chroma == "420" ? "420" : "auto");
        SelectByTag(BitrateChoices, s.Video.BitrateMbps.ToString());
        SelectByTag(PriorityChoices, s.Video.Priority);
        ClipboardToggle.IsChecked = s.ClipboardSync;
        VirtualAutoOff.IsChecked = s.VirtualDisplayOffOnDisconnect;
        RefreshDriverStatus();
        StartWithWindows.IsChecked = AutoStart.IsEnabled();
        CloseToTray.IsChecked = s.CloseToTray;
        SelectByTag(LanguageChoices, Lingua.Esiste(s.Language) ? s.Language : "auto");

        QuickPressure.IsChecked = PenPressure.IsChecked = s.Pen.Pressure;
        QuickTilt.IsChecked = PenTilt.IsChecked = s.Pen.Tilt;
        QuickHover.IsChecked = PenHover.IsChecked = s.Pen.Hover;
        QuickPalm.IsChecked = PenPalm.IsChecked = s.Pen.PalmRejection;
        CurveSlider.Value = s.Pen.PressureCurve;
        CurveValue.Text = CurveLabel(s.Pen.PressureCurve);
        _loading = false;
    }

    private static void SelectByTag(Panel panel, string tag)
    {
        foreach (var rb in panel.Children.OfType<RadioButton>())
            rb.IsChecked = (string)rb.Tag == tag;
    }

    private static string? CheckedTag(Panel panel) => panel.Children.OfType<RadioButton>().FirstOrDefault(r => r.IsChecked == true)?.Tag as string;

    private void Video_Click(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        var v = _host.Settings.Video;
        v.Encoder = CheckedTag(EncoderChoices) ?? "auto";
        v.MaxFps = int.TryParse(CheckedTag(FpsChoices), out int f) ? f : 60;
        v.MaxWidth = int.TryParse(CheckedTag(ResChoices), out int w) ? w : -1;
        v.Chroma = CheckedTag(ChromaChoices) ?? "auto";
        v.BitrateMbps = int.TryParse(CheckedTag(BitrateChoices), out int b) ? b : 0;
        v.Priority = CheckedTag(PriorityChoices) ?? "auto";
        _host.ApplySettings();
    }

    private void Startup_Click(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        AutoStart.Set(StartWithWindows.IsChecked == true);
        _host.Settings.CloseToTray = CloseToTray.IsChecked == true;
        _host.Settings.ClipboardSync = ClipboardToggle.IsChecked == true;
        _host.Settings.VirtualDisplayOffOnDisconnect = VirtualAutoOff.IsChecked == true;
        _host.ApplySettings();
        StartWithWindows.IsChecked = AutoStart.IsEnabled();
    }

    private static string CurveLabel(double v) => v < 0.85 ? Tr("Morbida") : v > 1.15 ? Tr("Dura") : Tr("Normale");

    private void Curve_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (CurveValue != null) CurveValue.Text = CurveLabel(e.NewValue);
    }

    private void Curve_Commit(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        _host.Settings.Pen.PressureCurve = Math.Round(CurveSlider.Value, 2);
        _host.ApplySettings();
    }

    private void QuickPen_Click(object sender, RoutedEventArgs e)
    {
        var p = _host.Settings.Pen;
        p.Pressure = QuickPressure.IsChecked == true;
        p.Tilt = QuickTilt.IsChecked == true;
        p.Hover = QuickHover.IsChecked == true;
        p.PalmRejection = QuickPalm.IsChecked == true;
        _host.ApplySettings();
        LoadSettingsIntoUi();
    }

    private void PenPage_Click(object sender, RoutedEventArgs e)
    {
        var p = _host.Settings.Pen;
        p.Pressure = PenPressure.IsChecked == true;
        p.Tilt = PenTilt.IsChecked == true;
        p.Hover = PenHover.IsChecked == true;
        p.PalmRejection = PenPalm.IsChecked == true;
        _host.ApplySettings();
        LoadSettingsIntoUi();
    }

    // ---------------- Informazioni e strumenti ----------------
    private void RefreshNetworkInfo()
    {
        var lines = new List<string> { $"{Tr("Nome:"),-7} {Environment.MachineName}", $"{Tr("Porte:"),-7} TCP {Ports.Tcp} · UDP {Ports.Input}, {Ports.Discovery}", "" };
        foreach (var (ni, addr, _) in NetUtil.ActiveIPv4())
        {
            string kind = (NetUtil.KindOf(ni) switch { LinkKind.Cable => Tr("Cavo"), LinkKind.WiFi => "Wi-Fi", _ => Tr("Rete") }).PadRight(5);
            lines.Add($"{kind}  {addr,-15}  {ni.Name}");
        }
        NetworkText.Text = string.Join(Environment.NewLine, lines);
    }

    private void Firewall_Click(object sender, RoutedEventArgs e)
    {
        string exe = Environment.ProcessPath ?? Process.GetCurrentProcess().MainModule!.FileName;
        string args = "/c netsh advfirewall firewall delete rule name=\"S-DrawLink\" >nul 2>&1 & " +
                      $"netsh advfirewall firewall add rule name=\"S-DrawLink\" dir=in action=allow program=\"{exe}\" enable=yes profile=any";
        try
        {
            var p = Process.Start(new ProcessStartInfo("cmd.exe", args) { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden });
            p?.WaitForExit(15000);
            MessageBox.Show(this, Tr("Regola del firewall aggiunta: S-DrawLink è raggiungibile su tutte le reti, compresa quella via cavo."), "S-DrawLink", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (System.ComponentModel.Win32Exception)
        {
            // L'utente ha annullato la richiesta di amministratore.
        }
    }

    private void Source_Click(object sender, RoutedEventArgs e) =>
        Process.Start(new ProcessStartInfo("https://github.com/stefcar/S-DrawLink") { UseShellExecute = true });

    private void Logs_Click(object sender, RoutedEventArgs e) =>
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{AppPaths.LogDir}\"") { UseShellExecute = true });

    private void Forget_Click(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show(this, Tr("Tutti i Surface abbinati dovranno inserire di nuovo il codice. Continuare?"), "S-DrawLink",
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        _host.ForgetTrustedClients();
    }
}
