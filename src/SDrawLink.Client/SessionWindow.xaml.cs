using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using SDrawLink.Client;
using SDrawLink.Common;
using SDrawLink.Input;
using SDrawLink.Protocol;
using SDrawLink.Ui;
using static SDrawLink.Common.Lingua;
using InputMode = SDrawLink.Client.InputMode;

namespace SDrawLink.ClientApp;

public sealed class MonitorItem
{
    public int Index { get; init; }
    public string Title { get; init; } = "";
    public string Detail { get; init; } = "";
    public Brush Background { get; init; } = Brushes.Transparent;
}

/// <summary>Ospita la finestra Win32 del video dentro WPF.</summary>
public sealed class VideoHost : HwndHost
{
    public IntPtr Hwnd { get; private set; }

    protected override HandleRef BuildWindowCore(HandleRef hwndParent)
    {
        Hwnd = NativeVideoWindow.Create(hwndParent.Handle, 100, 100);
        return new HandleRef(this, Hwnd);
    }

    protected override void DestroyWindowCore(HandleRef hwnd) => NativeVideoWindow.DestroyWindow(hwnd.Handle);
}

public partial class SessionWindow : Window
{
    private readonly ClientSession _session;
    private PointerCapture? _capture;
    private GdiPresenter? _presenter;
    private readonly GestureTranslator _gestures = new();
    private readonly DispatcherTimer _fastTimer;
    private readonly DispatcherTimer _noticeTimer;
    private CursorWindow? _cursor;
    private double _dpiX = 1, _dpiY = 1;
    private readonly HashSet<ushort> _keysDown = new();

    // Barra a scomparsa
    private bool _toolbarCollapsed;
    private double _lastToolbarUse = Clock.Ms;
    private double _edgeHoverSince;

    // Appunti
    private int _lastClipboardHash;
    private bool _clipboardListening;

    public SessionWindow(ClientSession session)
    {
        _session = session;
        InitializeComponent();
        Traduttore.Collega(this, () => { ApplySettingsTexts(); RefreshMonitors(); OnServerSettings(); });
        _fastTimer = new DispatcherTimer(DispatcherPriority.Send) { Interval = TimeSpan.FromMilliseconds(50) };
        _fastTimer.Tick += FastTick;
        _noticeTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4.5) };
        _noticeTimer.Tick += (_, _) => { _noticeTimer.Stop(); NoticePopup.IsOpen = false; };

        Loaded += OnLoaded;
        Closed += OnClosed;
        SizeChanged += (_, _) => { UpdateViewSize(); PlacePopups(); };
        PreviewKeyDown += OnPreviewKeyDown;
        PreviewKeyUp += OnPreviewKeyUp;
        Deactivated += (_, _) => { ReleaseKeys(); SetPopupsVisible(false); };
        Activated += (_, _) => SetPopupsVisible(true);
        Toolbar.SizeChanged += (_, _) => PlacePopups();
        Handle.SizeChanged += (_, _) => PlacePopups();
        StatusPill.SizeChanged += (_, _) => PlacePopups();
        NoticeBox.SizeChanged += (_, _) => PlacePopups();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        var dpi = VisualTreeHelper.GetDpi(this);
        _dpiX = dpi.DpiScaleX;
        _dpiY = dpi.DpiScaleY;

        // Video: presentatore GDI sul suo thread, buffer di decodifica = DIB del presentatore.
        _presenter = new GdiPresenter(Video.Hwnd, _session.TakeFrame) { InkEnabled = App.Settings.PredictiveInk };
        _session.SetAllocator(_presenter);
        _session.FrameAvailable += _presenter.SignalFrame;

        _capture = new PointerCapture(Video.Hwnd)
        {
            VideoRect = () => _presenter.VideoRect,
            PalmRejection = (_session.PenOptions & PenOptions.PalmRejection) != 0,
        };
        _capture.Pen += OnPen;
        _capture.Touch += OnTouch;
        _capture.PenHover += OnPenHover;
        _capture.Key += (vk, down) => SendKey(vk, down);
        _capture.Paint += _presenter.Repaint;
        _gestures.Action += (a, x, y, v) => _session.SendMouse(a, x, y, v);

        _session.CursorMoved += OnCursorMoved;
        _session.MonitorsChanged += () => Dispatcher.InvokeAsync(RefreshMonitors);
        _session.SettingsChanged += () => Dispatcher.InvokeAsync(OnServerSettings);
        _session.StatsUpdated += st => Dispatcher.InvokeAsync(() => ShowStats(st));
        _session.ClipboardReceived += (k, d) => Dispatcher.InvokeAsync(() => ApplyClipboard(k, d));
        _session.Notice += text => Dispatcher.InvokeAsync(() => ShowNotice(text));

        if (App.Settings.Input == InputMode.PenAndTouch) ModeBoth.IsChecked = true; else ModePen.IsChecked = true;
        _cursor = new CursorWindow { Owner = this };

        StatusServer.Text = _session.ServerName;
        RefreshMonitors();
        OnServerSettings();
        ApplySettingsTexts();
        UpdateViewSize();
        SetPopupsVisible(true);
        if (App.Settings.Toolbar == ToolbarMode.Hidden) CollapseToolbar(true);
        StartClipboardListener();
        _fastTimer.Start();
        _presenter.SignalFrame(); // nel caso un fotogramma fosse già pronto
        Activate();
        Focus();
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        _dpiX = newDpi.DpiScaleX;
        _dpiY = newDpi.DpiScaleY;
        UpdateViewSize();
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        _fastTimer.Stop();
        ReleaseKeys();
        StopClipboardListener();
        SetPopupsVisible(false);
        _cursor?.Close();
        _capture?.Dispose();
        if (_presenter != null) _session.FrameAvailable -= _presenter.SignalFrame;
        _session.CursorMoved -= OnCursorMoved;
        _presenter?.Dispose();
    }

    // ---------------- Input ----------------

    private void OnPen(PenSample s)
    {
        uint seq = _session.SendPen(s);
        _presenter?.AddInk(seq, s);
    }

    private void OnTouch(TouchContact c)
    {
        if (App.Settings.Fingers == FingerMode.MouseGestures)
        {
            var (_, _, vw, vh) = _presenter?.VideoRect ?? (0, 0, 1, 1);
            _gestures.PxPerUnitX = vw / 65535.0;
            _gestures.PxPerUnitY = vh / 65535.0;
            _gestures.OnTouch(c);
        }
        else _session.SendTouch(c);
    }

    private void FastTick(object? sender, EventArgs e)
    {
        _capture?.Keepalive();
        _gestures.Tick();

        // Barra automatica: si nasconde dopo 3 s senza usarla.
        if (App.Settings.Toolbar == ToolbarMode.Auto && !_toolbarCollapsed && Clock.Ms - _lastToolbarUse > 3000
            && !MonitorPopup.IsOpen && !SettingsPopup.IsOpen && _keysDown.Count == 0)
            CollapseToolbar(true);
    }

    /// <summary>La penna sospesa vicino al bordo della barra la fa ricomparire (dopo una breve sosta).</summary>
    private void OnPenHover(int px, int py)
    {
        if (!_toolbarCollapsed || App.Settings.Toolbar != ToolbarMode.Auto) { _edgeHoverSince = 0; return; }
        double x = px / _dpiX, y = py / _dpiY;
        double w = Root.ActualWidth, h = Root.ActualHeight;
        bool nearEdge = App.Settings.ToolbarRight ? x > w - 70 : x < 70;
        bool nearMiddle = Math.Abs(y - h / 2) < 260;
        if (nearEdge && nearMiddle)
        {
            if (_edgeHoverSince == 0) _edgeHoverSince = Clock.Ms;
            else if (Clock.Ms - _edgeHoverSince > 150) { CollapseToolbar(false); _edgeHoverSince = 0; }
        }
        else _edgeHoverSince = 0;
    }

    // ---------------- Video e layout ----------------

    private void UpdateViewSize()
    {
        int w = (int)Math.Round(Root.ActualWidth * _dpiX);
        int h = (int)Math.Round(Root.ActualHeight * _dpiY);
        if (w > 0 && h > 0)
        {
            _session.SetViewSize(w, h);
            _session.RequestKeyframe();
        }
    }

    private void PlacePopups()
    {
        double w = Root.ActualWidth, h = Root.ActualHeight;
        if (w <= 0) return;
        var tb = _toolbarCollapsed ? (FrameworkElement)Handle : Toolbar;
        double tw = tb.ActualWidth, th = tb.ActualHeight;
        double margin = _toolbarCollapsed ? 4 : 20;
        ToolbarPopup.HorizontalOffset = App.Settings.ToolbarRight ? w - tw - margin : margin;
        ToolbarPopup.VerticalOffset = (h - th) / 2;
        StatusPopup.HorizontalOffset = (w - StatusPill.ActualWidth) / 2;
        StatusPopup.VerticalOffset = 20;
        NoticePopup.HorizontalOffset = (w - NoticeBox.ActualWidth) / 2;
        NoticePopup.VerticalOffset = h - NoticeBox.ActualHeight - 40;
        var place = App.Settings.ToolbarRight ? PlacementMode.Left : PlacementMode.Right;
        MonitorPopup.Placement = SettingsPopup.Placement = place;
        CollapseIcon.Data = Geometry.Parse(App.Settings.ToolbarRight ? "M9,6 L15,12 L9,18" : "M15,6 L9,12 L15,18");
    }

    private void SetPopupsVisible(bool visible)
    {
        ToolbarPopup.IsOpen = visible;
        StatusPopup.IsOpen = visible && App.Settings.ShowStatus;
        if (!visible) { MonitorPopup.IsOpen = false; SettingsPopup.IsOpen = false; NoticePopup.IsOpen = false; }
        PlacePopups();
    }

    private void CollapseToolbar(bool collapse)
    {
        _toolbarCollapsed = collapse;
        Toolbar.Visibility = collapse ? Visibility.Collapsed : Visibility.Visible;
        Handle.Visibility = collapse ? Visibility.Visible : Visibility.Collapsed;
        if (!collapse) _lastToolbarUse = Clock.Ms;
        // Riapro il popup per adattarne la dimensione al nuovo contenuto.
        if (ToolbarPopup.IsOpen) { ToolbarPopup.IsOpen = false; ToolbarPopup.IsOpen = true; }
        Dispatcher.InvokeAsync(PlacePopups, DispatcherPriority.Loaded);
    }

    private void Toolbar_Interaction(object sender, EventArgs e) => _lastToolbarUse = Clock.Ms;

    private void Handle_Activate(object sender, EventArgs e) => CollapseToolbar(false);

    private void Collapse_Click(object sender, RoutedEventArgs e) => CollapseToolbar(true);

    private double _cx, _cy;
    private bool _cv, _cursorPending;

    private void OnCursorMoved(double x, double y, bool visible)
    {
        _cx = x; _cy = y; _cv = visible;
        if (_cursorPending) return;
        _cursorPending = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Render, new Action(() =>
        {
            _cursorPending = false;
            if (_cursor == null || _presenter == null) return;
            bool show = _cv && _presenter.HasFrame && !(_capture?.PenActive ?? false) && IsActive;
            if (!show) { _cursor.Hide(); return; }
            var (vx, vy, vw, vh) = _presenter.VideoRect;
            var origin = Root.PointToScreen(new Point(0, 0)); // pixel fisici
            double sx = (origin.X + vx + _cx * vw) / _dpiX, sy = (origin.Y + vy + _cy * vh) / _dpiY;
            _cursor.Left = sx - _cursor.Width / 2;
            _cursor.Top = sy - _cursor.Height / 2;
            if (!_cursor.IsVisible) _cursor.Show();
        }));
    }

    // ---------------- Barra strumenti ----------------

    private void Mode_Checked(object sender, RoutedEventArgs e)
    {
        App.Settings.Input = ModeBoth.IsChecked == true ? InputMode.PenAndTouch : InputMode.PenOnly;
        App.SaveSettings();
        if (_capture != null) _capture.TouchEnabled = App.Settings.Input == InputMode.PenAndTouch;
        _gestures.Reset();
    }

    private void Undo_Click(object sender, RoutedEventArgs e) => _session.SendShortcut(ShortcutKind.Undo);
    private void Redo_Click(object sender, RoutedEventArgs e) => _session.SendShortcut(ShortcutKind.Redo);

    private void Modifier_Click(object sender, RoutedEventArgs e)
    {
        var t = (ToggleButton)sender;
        ushort vk = ushort.Parse((string)t.Tag);
        SendKey(vk, t.IsChecked == true);
    }

    private void Keyboard_Click(object sender, RoutedEventArgs e)
    {
        TouchKeyboard.Toggle();
        Focus();
    }

    private void Monitor_Click(object sender, RoutedEventArgs e)
    {
        RefreshMonitors();
        MonitorPopup.IsOpen = !MonitorPopup.IsOpen;
    }

    private void RefreshMonitors()
    {
        var accent = (Brush)FindResource("Accent");
        MonitorItems.ItemsSource = _session.Monitors.Select(m => new MonitorItem
        {
            Index = m.Index,
            Title = m.Name.StartsWith("Surface", StringComparison.Ordinal) ? m.Name : Tr("Monitor {0}", m.Index + 1) + (m.Primary ? " · " + Tr("principale") : ""),
            Detail = $"{m.Width}×{m.Height}",
            Background = m.Index == _session.ActiveMonitor ? accent : Brushes.Transparent,
        }).ToList();
        var active = _session.Monitors.FirstOrDefault(m => m.Index == _session.ActiveMonitor);
        StatusMonitor.Text = active == null ? "" : active.Name.StartsWith("Surface", StringComparison.Ordinal) ? Tr("Secondo monitor") : Tr("Monitor {0}", active.Index + 1);
    }

    private void OnServerSettings()
    {
        var o = _session.PenOptions;
        if (_capture != null)
        {
            _capture.PalmRejection = (o & PenOptions.PalmRejection) != 0;
            _capture.TouchEnabled = App.Settings.Input == InputMode.PenAndTouch;
        }
        bool available = (o & PenOptions.VirtualDisplayAvailable) != 0;
        bool on = (o & PenOptions.VirtualDisplayOn) != 0;
        VirtualSeparator.Visibility = VirtualButton.Visibility =
            (o & PenOptions.VirtualDisplayUnsupported) != 0 ? Visibility.Collapsed : Visibility.Visible;
        VirtualTitle.Text = on ? Tr("Spegni il secondo monitor") : Tr("Usa il Surface come secondo monitor");
        VirtualDetail.Text = on ? Tr("Torna a replicare un monitor del PC")
            : available ? Tr("Estende il desktop del PC su questo schermo")
            : Tr("Serve il driver del monitor virtuale: installalo dal PC (Informazioni)");
        VirtualButton.IsEnabled = available || on;
        VirtualButton.Opacity = VirtualButton.IsEnabled ? 1 : 0.6;
    }

    private void MonitorItem_Click(object sender, RoutedEventArgs e)
    {
        MonitorPopup.IsOpen = false;
        int index = (int)((Button)sender).Tag;
        if (index != _session.ActiveMonitor) _session.SelectMonitor(index);
    }

    private void Virtual_Click(object sender, RoutedEventArgs e)
    {
        MonitorPopup.IsOpen = false;
        bool on = (_session.PenOptions & PenOptions.VirtualDisplayOn) != 0;
        _session.SetVirtualDisplay(!on);
        ShowNotice(on ? Tr("Spegnimento del secondo monitor…") : Tr("Preparazione del secondo monitor sul PC…"));
    }

    private void Settings_Click(object sender, RoutedEventArgs e)
    {
        ApplySettingsTexts();
        SettingsPopup.IsOpen = !SettingsPopup.IsOpen;
    }

    private void ApplySettingsTexts()
    {
        ToolbarModeText.Text = App.Settings.Toolbar switch
        {
            ToolbarMode.Always => Tr("Sempre visibile"),
            ToolbarMode.Hidden => Tr("Nascosta (tocca la linguetta per aprirla)"),
            _ => Tr("Automatica: si nasconde e ricompare avvicinando la penna"),
        };
        FingersText.Text = App.Settings.Fingers == FingerMode.MouseGestures
            ? Tr("Gesti come mouse: tocco = clic, pizzico = zoom, due dita = scorri")
            : Tr("Touch nativo: il programma sul PC riceve le dita");
        InkText.Text = App.Settings.PredictiveInk ? Tr("Attivo: il tratto appare subito sotto la penna") : Tr("Disattivo");
        ToggleStatusText.Text = App.Settings.ShowStatus ? Tr("Nascondi la barra di stato") : Tr("Mostra la barra di stato");
        ToolbarSideText.Text = App.Settings.ToolbarRight ? Tr("Sposta la barra a sinistra") : Tr("Sposta la barra a destra");
        LanguageText.Text = App.LanguageLabel;
    }

    private void ToolbarMode_Click(object sender, RoutedEventArgs e)
    {
        App.Settings.Toolbar = (ToolbarMode)(((int)App.Settings.Toolbar + 1) % 3);
        App.SaveSettings();
        ApplySettingsTexts();
        _lastToolbarUse = Clock.Ms;
        if (App.Settings.Toolbar == ToolbarMode.Always && _toolbarCollapsed) CollapseToolbar(false);
    }

    private void Fingers_Click(object sender, RoutedEventArgs e)
    {
        App.Settings.Fingers = App.Settings.Fingers == FingerMode.NativeTouch ? FingerMode.MouseGestures : FingerMode.NativeTouch;
        App.SaveSettings();
        _gestures.Reset();
        ApplySettingsTexts();
    }

    private void Ink_Click(object sender, RoutedEventArgs e)
    {
        App.Settings.PredictiveInk = !App.Settings.PredictiveInk;
        App.SaveSettings();
        if (_presenter != null)
        {
            _presenter.InkEnabled = App.Settings.PredictiveInk;
            if (!App.Settings.PredictiveInk) _presenter.ClearInk();
        }
        ApplySettingsTexts();
    }

    private void ToggleStatus_Click(object sender, RoutedEventArgs e)
    {
        App.Settings.ShowStatus = !App.Settings.ShowStatus;
        App.SaveSettings();
        StatusPopup.IsOpen = App.Settings.ShowStatus;
        ApplySettingsTexts();
        SettingsPopup.IsOpen = false;
    }

    private void ToolbarSide_Click(object sender, RoutedEventArgs e)
    {
        App.Settings.ToolbarRight = !App.Settings.ToolbarRight;
        App.SaveSettings();
        SettingsPopup.IsOpen = false;
        ApplySettingsTexts();
        PlacePopups();
    }

    private void Language_Click(object sender, RoutedEventArgs e)
    {
        App.NextLanguage();
        ApplySettingsTexts();
    }

    private void Guide_Click(object sender, RoutedEventArgs e)
    {
        SettingsPopup.IsOpen = false;
        FinestraGuida.Mostra(this);
    }

    private void Keyframe_Click(object sender, RoutedEventArgs e)
    {
        _session.RequestKeyframe();
        _presenter?.ClearInk();
        SettingsPopup.IsOpen = false;
    }

    private void Disconnect_Click(object sender, RoutedEventArgs e) => Close();

    private void ShowStats(ClientStats st)
    {
        if (_presenter is { HasFrame: false } && st.Fps < 1) return;
        var parts = new List<string>();
        if (st.InputToPhotonMs > 0) parts.Add(Tr("penna→schermo {0} ms", Math.Round(st.InputToPhotonMs)));
        else if (st.RttMs > 0) parts.Add($"{Math.Max(1, Math.Round(st.RttMs / 2))} ms");
        parts.Add($"{Math.Round(st.Fps)} fps");
        parts.Add((st.Codec.StartsWith("hevc", StringComparison.Ordinal) ? "HEVC" : "H.264") + (st.Full444 ? " 4:4:4" : "") + (st.Hardware ? " · GPU" : ""));
        StatusStats.Text = string.Join(" · ", parts);
        StatusDot.Fill = st.RttMs > 40 ? (Brush)FindResource("Warning") : (Brush)FindResource("Success");
    }

    private void ShowNotice(string text)
    {
        NoticeText.Text = text;
        NoticePopup.IsOpen = IsActive;
        Dispatcher.InvokeAsync(PlacePopups, DispatcherPriority.Loaded);
        _noticeTimer.Stop();
        _noticeTimer.Start();
    }

    // ---------------- Tastiera ----------------

    private void SendKey(ushort vk, bool down)
    {
        _session.SendKey(vk, down);
        if (down) _keysDown.Add(vk); else _keysDown.Remove(vk);
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key == Key.ImeProcessed || key == Key.DeadCharProcessed) return;
        ushort vk = (ushort)KeyInterop.VirtualKeyFromKey(key);
        if (vk == 0) return;
        SendKey(vk, true);
        e.Handled = true;
    }

    private void OnPreviewKeyUp(object sender, KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        ushort vk = (ushort)KeyInterop.VirtualKeyFromKey(key);
        if (vk == 0) return;
        SendKey(vk, false);
        e.Handled = true;
    }

    /// <summary>Se la finestra perde il fuoco, rilascia i tasti ancora premuti sul PC.</summary>
    private void ReleaseKeys()
    {
        foreach (var vk in _keysDown.ToList()) _session.SendKey(vk, false);
        _keysDown.Clear();
        KeyCtrl.IsChecked = KeyShift.IsChecked = KeyAlt.IsChecked = false;
    }

    // ---------------- Appunti condivisi ----------------

    [DllImport("user32.dll", SetLastError = true)] private static extern bool AddClipboardFormatListener(IntPtr hwnd);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool RemoveClipboardFormatListener(IntPtr hwnd);

    private void StartClipboardListener()
    {
        var src = HwndSource.FromHwnd(new WindowInteropHelper(this).Handle);
        if (src == null) return;
        src.AddHook(ClipboardHook);
        _clipboardListening = AddClipboardFormatListener(src.Handle);
    }

    private void StopClipboardListener()
    {
        if (!_clipboardListening) return;
        RemoveClipboardFormatListener(new WindowInteropHelper(this).Handle);
        _clipboardListening = false;
    }

    private IntPtr ClipboardHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == 0x031D) // WM_CLIPBOARDUPDATE
            Dispatcher.InvokeAsync(() =>
            {
                var item = ClipboardSync.Read();
                if (item == null) return;
                int hash = ClipboardSync.Hash(item.Value.Data);
                if (hash == _lastClipboardHash) return; // è quello che ho appena ricevuto dal PC
                _lastClipboardHash = hash;
                _session.SendClipboard(item.Value.Kind, item.Value.Data);
            }, DispatcherPriority.Background);
        return IntPtr.Zero;
    }

    private void ApplyClipboard(ClipboardKind kind, byte[] data)
    {
        _lastClipboardHash = ClipboardSync.Hash(data);
        ClipboardSync.Write(kind, data);
    }
}

/// <summary>Piccolo cerchio che mostra dove si trova il mouse del PC; non intercetta penna e dita.</summary>
public sealed class CursorWindow : Window
{
    public CursorWindow()
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        Focusable = false;
        Width = Height = 16;
        ResizeMode = ResizeMode.NoResize;
        Content = new System.Windows.Shapes.Ellipse
        {
            Width = 14, Height = 14, Stroke = Brushes.White, StrokeThickness = 2,
            Fill = new SolidColorBrush(Color.FromArgb(0x66, 0x4F, 0x46, 0xE5)),
        };
        SourceInitialized += (_, _) =>
        {
            var h = new WindowInteropHelper(this).Handle;
            const int GWL_EXSTYLE = -20;
            const long WS_EX_TRANSPARENT = 0x20, WS_EX_TOOLWINDOW = 0x80, WS_EX_NOACTIVATE = 0x08000000;
            long ex = GetWindowLongPtr(h, GWL_EXSTYLE).ToInt64();
            SetWindowLongPtr(h, GWL_EXSTYLE, new IntPtr(ex | WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE));
        };
    }

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern IntPtr GetWindowLongPtr(IntPtr h, int i);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] private static extern IntPtr SetWindowLongPtr(IntPtr h, int i, IntPtr v);
}
