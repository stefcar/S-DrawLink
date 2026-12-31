using System.Net;
using System.Windows;
using System.Windows.Input;
using SDrawLink.Client;
using SDrawLink.Common;
using SDrawLink.Net;
using SDrawLink.Protocol;
using SDrawLink.Ui;
using static SDrawLink.Common.Lingua;

namespace SDrawLink.ClientApp;

public sealed class ServerItem
{
    public required FoundServer Server { get; init; }
    public string Title => Server.Name;
    public string Subtitle => Server.Busy
        ? Server.LinkLabel + " · " + Tr("già collegato a un altro dispositivo")
        : Server.LinkLabel + " · " + Tr("latenza stimata {0} ms", Math.Max(1, Math.Round(Server.RttMs / 2)));
    public bool IsCable => Server.Link == LinkKind.Cable;
    public bool Recommended { get; init; }
    public bool Busy => Server.Busy;
    /// <summary>Etichetta a destra: tradotta qui, perché i testi dentro i modelli non passano da Traduttore.</summary>
    public string Badge => Busy ? Tr("Occupato") : Tr("Consigliato");
}

public partial class ConnectWindow : Window
{
    private ClientSession? _session;
    private SessionWindow? _sessionWindow;
    private bool _searching;
    private bool _connecting;
    private CancellationTokenSource? _autoRefresh;

    public ConnectWindow()
    {
        InitializeComponent();
        Traduttore.Collega(this, RefreshTexts);
        LanguageButton.Content = App.LanguageLabel;
        KeyDown += (_, e) => { if (e.Key == Key.F1) FinestraGuida.Mostra(this); };
        StateChanged += (_, _) => Root.Margin = WindowState == WindowState.Maximized ? new Thickness(7) : new Thickness(0);
        ManualAddress.Text = App.Settings.LastManualAddress;
        Loaded += async (_, _) => await SearchAsync();
        Closed += (_, _) =>
        {
            _autoRefresh?.Cancel();
            _session?.Dispose();
            Application.Current.Shutdown();
        };
    }

    /// <summary>Testi scritti dal codice, riscritti quando cambia la lingua.</summary>
    private void RefreshTexts()
    {
        LanguageButton.Content = App.LanguageLabel;
        UpdateConnectButton();
        if (ServerList.ItemsSource is List<ServerItem> items) { ServerList.ItemsSource = null; ServerList.ItemsSource = items; }
        if (EmptyState.Visibility == Visibility.Visible && !_searching) _ = SearchAsync();
    }

    private void Guide_Click(object sender, RoutedEventArgs e) => FinestraGuida.Mostra(this);

    private void Language_Click(object sender, RoutedEventArgs e)
    {
        App.NextLanguage();
        LanguageButton.Content = App.LanguageLabel;
    }

    // ---------------- Barra del titolo ----------------
    private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void Maximize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    // ---------------- Ricerca ----------------
    private async void Search_Click(object sender, RoutedEventArgs e) => await SearchAsync();

    private async Task SearchAsync()
    {
        if (_searching || _connecting) return;
        _searching = true;
        var previous = (ServerList.SelectedItem as ServerItem)?.Server;
        if (ServerList.Items.Count == 0)
        {
            EmptyState.Visibility = Visibility.Visible;
            EmptyTitle.Text = Tr("Ricerca dei PC in corso…");
            EmptyHint.Text = "";
        }
        try
        {
            var found = await DiscoveryClient.SearchAsync(TimeSpan.FromMilliseconds(1200));
            var items = found.Select((s, i) => new ServerItem { Server = s, Recommended = i == 0 && !s.Busy && found.Count > 1 && s.Link == LinkKind.Cable }).ToList();
            ServerList.ItemsSource = items;

            var select = items.FirstOrDefault(i => previous != null && i.Server.Id == previous.Id && i.Server.Link == previous.Link)
                         ?? items.FirstOrDefault(i => i.Server.Id == App.Settings.LastServerId && !i.Busy)
                         ?? items.FirstOrDefault(i => !i.Busy)
                         ?? items.FirstOrDefault();
            ServerList.SelectedItem = select;

            if (items.Count == 0)
            {
                EmptyState.Visibility = Visibility.Visible;
                EmptyTitle.Text = Tr("Nessun PC trovato");
                EmptyHint.Text = Tr("Apri S-DrawLink sul PC e collega il Surface con il cavo o alla stessa rete Wi-Fi. Se il PC non compare, apri la Guida › Risoluzione dei problemi.");
            }
            else EmptyState.Visibility = Visibility.Collapsed;
        }
        catch (Exception ex)
        {
            Log.Error("Ricerca PC", ex);
            EmptyTitle.Text = Tr("Ricerca non riuscita");
            EmptyHint.Text = ex.Message;
        }
        finally
        {
            _searching = false;
            UpdateConnectButton();
            ScheduleAutoRefresh();
        }
    }

    /// <summary>Finché la finestra è aperta e non c'è una sessione, ripete la ricerca ogni pochi secondi.</summary>
    private void ScheduleAutoRefresh()
    {
        _autoRefresh?.Cancel();
        _autoRefresh = new CancellationTokenSource();
        var token = _autoRefresh.Token;
        _ = Task.Delay(4000, token).ContinueWith(async t =>
        {
            if (t.IsCanceled) return;
            await Dispatcher.InvokeAsync(async () =>
            {
                if (IsVisible && !_connecting && _session == null && PairingOverlay.Visibility != Visibility.Visible)
                    await SearchAsync();
            });
        }, TaskScheduler.Default);
    }

    private void ServerList_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e) => UpdateConnectButton();

    private async void ServerList_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (ServerList.SelectedItem is ServerItem item && !item.Busy) await ConnectAsync(item.Server.Address, item.Server.TcpPort, item.Server.Id, item.Server.Name);
    }

    private void UpdateConnectButton()
    {
        if (_connecting) { ConnectButton.Content = Tr("Connessione in corso…"); ConnectButton.IsEnabled = false; return; }
        if (ServerList.SelectedItem is ServerItem item)
        {
            ConnectButton.Content = Tr("Connetti a {0}", item.Server.Name);
            ConnectButton.IsEnabled = !item.Busy;
        }
        else
        {
            ConnectButton.Content = Tr("Connetti");
            ConnectButton.IsEnabled = false;
        }
    }

    private void ShowMessage(string? text)
    {
        MessageCard.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
        MessageText.Text = text ?? "";
    }

    // ---------------- Connessione ----------------
    private async void Connect_Click(object sender, RoutedEventArgs e)
    {
        if (ServerList.SelectedItem is ServerItem item)
            await ConnectAsync(item.Server.Address, item.Server.TcpPort, item.Server.Id, item.Server.Name);
    }

    private void ManualToggle_Click(object sender, RoutedEventArgs e)
    {
        ManualPanel.Visibility = ManualPanel.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
        if (ManualPanel.Visibility == Visibility.Visible) ManualAddress.Focus();
    }

    private async void ManualConnect_Click(object sender, RoutedEventArgs e) => await ManualConnectAsync();

    private async void ManualAddress_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) await ManualConnectAsync();
    }

    private async Task ManualConnectAsync()
    {
        string text = ManualAddress.Text.Trim();
        int port = Ports.Tcp;
        string host = text;
        int colon = text.LastIndexOf(':');
        if (colon > 0 && int.TryParse(text[(colon + 1)..], out int p)) { host = text[..colon]; port = p; }

        IPAddress? addr;
        if (!IPAddress.TryParse(host, out addr))
        {
            try { addr = (await Dns.GetHostAddressesAsync(host)).FirstOrDefault(a => a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork); }
            catch { addr = null; }
        }
        if (addr == null) { ShowMessage(Tr("\"{0}\" non è un indirizzo valido.", text)); return; }
        App.Settings.LastManualAddress = text;
        App.SaveSettings();
        await ConnectAsync(addr, port, App.Settings.LastServerId.Length > 0 ? App.Settings.LastServerId : null, host);
    }

    private async Task ConnectAsync(IPAddress address, int port, string? serverId, string displayName)
    {
        if (_connecting) return;
        _connecting = true;
        _autoRefresh?.Cancel();
        ShowMessage(null);
        UpdateConnectButton();

        var session = new ClientSession(App.Settings);
        session.PairingRequired += err => Dispatcher.InvokeAsync(() => ShowPairing(displayName, err));
        session.Connected += () => Dispatcher.InvokeAsync(() => OnConnected(session));
        session.Rejected += reason => Dispatcher.InvokeAsync(() => ShowMessage(reason));
        session.Disconnected += reason => Dispatcher.InvokeAsync(() => OnDisconnected(session, reason));
        _session = session;

        try
        {
            await session.ConnectAsync(address, port, serverId);
        }
        catch (Exception ex)
        {
            Log.Warn("Connessione fallita: " + ex.Message);
            ShowMessage(ex.Message);
            _session = null;
            session.Dispose();
            _connecting = false;
            UpdateConnectButton();
            ScheduleAutoRefresh();
        }
    }

    private void ShowPairing(string name, string? error)
    {
        PairingText.Text = Tr("Inserisci il codice a 6 cifre che compare ora su S-DrawLink di {0}.", name);
        PairingError.Text = error ?? "";
        PairingError.Visibility = string.IsNullOrEmpty(error) ? Visibility.Collapsed : Visibility.Visible;
        PairingOverlay.Visibility = Visibility.Visible;
        PairingCode.Text = "";
        PairingCode.Focus();
    }

    private void PairingConfirm_Click(object sender, RoutedEventArgs e) => SubmitPairing();

    private void PairingCode_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) SubmitPairing();
    }

    private void SubmitPairing()
    {
        string code = new string(PairingCode.Text.Where(char.IsDigit).ToArray());
        if (code.Length != 6)
        {
            PairingError.Text = Tr("Il codice è di 6 cifre.");
            PairingError.Visibility = Visibility.Visible;
            return;
        }
        PairingError.Visibility = Visibility.Collapsed;
        _session?.SendPairCode(code);
    }

    private void PairingCancel_Click(object sender, RoutedEventArgs e)
    {
        PairingOverlay.Visibility = Visibility.Collapsed;
        _session?.Disconnect();
    }

    private void OnConnected(ClientSession session)
    {
        if (_session != session) return;
        PairingOverlay.Visibility = Visibility.Collapsed;
        App.SaveSettings(); // token di abbinamento
        _sessionWindow = new SessionWindow(session);
        var thisWindow = _sessionWindow;
        thisWindow.Closed += (_, _) =>
        {
            if (_sessionWindow == thisWindow) _sessionWindow = null;
            if (_session == session) session.Disconnect();
        };
        _sessionWindow.Show();
        Hide();
    }

    private void OnDisconnected(ClientSession session, string reason)
    {
        if (_session != session) return;
        _session = null;
        _connecting = false;
        PairingOverlay.Visibility = Visibility.Collapsed;
        bool hadWindow = _sessionWindow != null;
        if (_sessionWindow != null)
        {
            var w = _sessionWindow;
            _sessionWindow = null;
            w.Close();
        }
        Show();
        Activate();
        if (MessageCard.Visibility != Visibility.Visible && reason != Tr("disconnesso dal Surface"))
            ShowMessage(hadWindow ? Tr("Connessione terminata: {0}.", reason) : Tr("Connessione non riuscita: {0}.", reason));
        UpdateConnectButton();
        _ = SearchAsync();
    }
}
