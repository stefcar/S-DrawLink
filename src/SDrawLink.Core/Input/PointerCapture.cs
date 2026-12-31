using System.Runtime.InteropServices;
using SDrawLink.Common;
using SDrawLink.Native;
using SDrawLink.Protocol;

namespace SDrawLink.Input;

/// <summary>
/// Lato Surface: legge penna e dita direttamente dai messaggi WM_POINTER della finestra,
/// prima che li elabori WPF. Così ogni campione parte verso il PC senza attese
/// (niente rendering, niente coda di input di WPF).
/// </summary>
public sealed class PointerCapture : IDisposable
{
    private delegate IntPtr WndProcDelegate(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);

    private readonly IntPtr _hwnd;
    private readonly WndProcDelegate _proc; // tenuto in vita per il GC
    private IntPtr _oldProc;
    private readonly object _gate = new();
    private readonly POINTER_PEN_INFO[] _history = new POINTER_PEN_INFO[64];

    private bool _penCaptured;     // punta appoggiata, tratto in corso
    private bool _penHovering;     // penna in aria sopra il video
    private bool _penOnUi;         // tratto iniziato sulla barra strumenti: lo gestisce WPF fino allo stacco
    private PenSample _lastPen;
    private double _lastPenSentMs;
    private double _lastPenSeenMs;

    private readonly Dictionary<uint, byte> _touchIds = new();
    private readonly HashSet<uint> _touchOnUi = new();
    private byte _nextTouchId;

    /// <summary>Rettangolo del video in pixel client (x, y, larghezza, altezza).</summary>
    public Func<(int X, int Y, int W, int H)> VideoRect { get; set; } = () => (0, 0, 1, 1);

    /// <summary>True se il punto (pixel client) è sopra un controllo dell'interfaccia (barra strumenti ecc.).</summary>
    public Func<int, int, bool> IsOverUi { get; set; } = (_, _) => false;

    public bool TouchEnabled { get; set; }
    public bool PalmRejection { get; set; } = true;
    public bool Enabled { get; set; } = true;

    public event Action<PenSample>? Pen;
    public event Action<TouchContact>? Touch;
    /// <summary>Penna in aria sopra la finestra (pixel client): serve a far comparire la barra vicino al bordo.</summary>
    public event Action<int, int>? PenHover;
    /// <summary>Tasto premuto/rilasciato mentre la finestra video ha il fuoco (codice VK).</summary>
    public event Action<ushort, bool>? Key;
    /// <summary>La finestra va ridisegnata (es. era coperta).</summary>
    public event Action? Paint;

    /// <summary>Diagnostica: dita scartate perché riconosciute come palmo.</summary>
    public int PalmRejected { get; private set; }
    private bool _confidenceSeen;   // il digitalizzatore segnala i contatti "intenzionali": allora uso l'indicazione
    private double _mmPerPx = 25.4 / 192;

    public bool PenActive => _penCaptured || _penHovering;

    public PointerCapture(IntPtr hwnd)
    {
        _hwnd = hwnd;
        _proc = WndProc;
        _oldProc = Win32.SetWindowLongPtr(hwnd, Win32.GWLP_WNDPROC, Marshal.GetFunctionPointerForDelegate(_proc));
        Win32.DisableInkFeedback(hwnd);
        try { uint dpi = GetDpiForWindow(hwnd); if (dpi > 0) _mmPerPx = 25.4 / dpi; } catch { }
    }

    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool ValidateRect(IntPtr hwnd, IntPtr rect);

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam)
    {
        switch (msg)
        {
            case 0x0014: // WM_ERASEBKGND: lo sfondo lo disegna il presentatore, niente sfarfallio
                return new IntPtr(1);
            case 0x000F: // WM_PAINT
                ValidateRect(hwnd, IntPtr.Zero);
                Paint?.Invoke();
                return IntPtr.Zero;
            case 0x0100: case 0x0104: // WM_KEYDOWN, WM_SYSKEYDOWN
                Key?.Invoke((ushort)wParam, true);
                return IntPtr.Zero;
            case 0x0101: case 0x0105: // WM_KEYUP, WM_SYSKEYUP
                Key?.Invoke((ushort)wParam, false);
                return IntPtr.Zero;
            case 0x02E0: // WM_DPICHANGED_AFTERPARENT
                try { uint dpi = GetDpiForWindow(hwnd); if (dpi > 0) _mmPerPx = 25.4 / dpi; } catch { }
                break;
        }
        if (Enabled && msg is >= Win32.WM_POINTERUPDATE and <= Win32.WM_POINTERCAPTURECHANGED and not Win32.WM_POINTERACTIVATE)
        {
            try
            {
                if (HandlePointer(msg, Win32.GetPointerId(wParam))) return IntPtr.Zero;
            }
            catch (Exception ex) { Log.Error("Gestione puntatore", ex); }
        }
        return Win32.CallWindowProc(_oldProc, hwnd, msg, wParam, lParam);
    }

    /// <summary>Restituisce true se il messaggio è stato consumato (non arriva a WPF).</summary>
    private bool HandlePointer(int msg, uint id)
    {
        if (!Win32.GetPointerType(id, out var type)) return false;
        return type switch
        {
            PointerInputType.Pen => HandlePen(msg, id),
            PointerInputType.Touch => HandleTouch(msg, id),
            _ => false,
        };
    }

    private bool HandlePen(int msg, uint id)
    {
        if (!Win32.GetPointerPenInfo(id, out var pi)) return false;
        var pt = pi.pointerInfo.ptPixelLocation;
        Win32.ScreenToClient(_hwnd, ref pt);
        var flags = pi.pointerInfo.pointerFlags;
        bool contact = (flags & PointerFlags.InContact) != 0;
        _lastPenSeenMs = Clock.Ms;

        lock (_gate)
        {
            if (_penOnUi)
            {
                if (msg is Win32.WM_POINTERUP or Win32.WM_POINTERCAPTURECHANGED or Win32.WM_POINTERLEAVE) _penOnUi = false;
                return false;
            }

            // Sopra la barra strumenti (e senza tratto in corso): lascio fare a WPF, così i pulsanti funzionano con la penna.
            if (!_penCaptured && IsOverUi(pt.X, pt.Y))
            {
                if (_penHovering) { EmitPen(PenPhase.Leave, _lastPen); _penHovering = false; }
                if (msg == Win32.WM_POINTERDOWN) _penOnUi = true;
                return false;
            }

            var (vx, vy, vw, vh) = VideoRect();
            bool inside = pt.X >= vx && pt.Y >= vy && pt.X < vx + vw && pt.Y < vy + vh;

            switch (msg)
            {
                case Win32.WM_POINTERDOWN:
                    if (!inside) return true;
                    _penCaptured = true;
                    _penHovering = true;
                    EmitPen(PenPhase.Down, Build(pi, pt, vx, vy, vw, vh));
                    return true;

                case Win32.WM_POINTERUPDATE:
                    if (_penCaptured && contact)
                    {
                        // Più campioni accorpati in un solo messaggio: li mando tutti, dal più vecchio.
                        uint count = Math.Min(pi.pointerInfo.historyCount, (uint)_history.Length);
                        if (count > 1 && Win32.GetPointerPenInfoHistory(id, ref count, _history))
                        {
                            for (int i = (int)count - 1; i >= 0; i--)
                            {
                                var h = _history[i];
                                var hp = h.pointerInfo.ptPixelLocation;
                                Win32.ScreenToClient(_hwnd, ref hp);
                                EmitPen(PenPhase.Move, Build(h, hp, vx, vy, vw, vh));
                            }
                        }
                        else EmitPen(PenPhase.Move, Build(pi, pt, vx, vy, vw, vh));
                    }
                    else if (!contact)
                    {
                        PenHover?.Invoke(pt.X, pt.Y);
                        if (_penCaptured) { _penCaptured = false; EmitPen(PenPhase.Up, Build(pi, pt, vx, vy, vw, vh)); }
                        if (inside) { _penHovering = true; EmitPen(PenPhase.Hover, Build(pi, pt, vx, vy, vw, vh)); }
                        else if (_penHovering) { _penHovering = false; EmitPen(PenPhase.Leave, _lastPen); }
                    }
                    return true;

                case Win32.WM_POINTERUP:
                    if (_penCaptured)
                    {
                        _penCaptured = false;
                        EmitPen(PenPhase.Up, Build(pi, pt, vx, vy, vw, vh));
                    }
                    return true;

                case Win32.WM_POINTERLEAVE:
                case Win32.WM_POINTERCAPTURECHANGED:
                    if (_penCaptured) { _penCaptured = false; EmitPen(PenPhase.Up, _lastPen); }
                    if (_penHovering) { _penHovering = false; EmitPen(PenPhase.Leave, _lastPen); }
                    return true;

                case Win32.WM_POINTERENTER:
                    return true;
            }
            return false;
        }
    }

    private static PenSample Build(in POINTER_PEN_INFO pi, POINT pt, int vx, int vy, int vw, int vh)
    {
        double nx = Math.Clamp((pt.X - vx) / (double)Math.Max(1, vw - 1), 0, 1);
        double ny = Math.Clamp((pt.Y - vy) / (double)Math.Max(1, vh - 1), 0, 1);
        bool contact = (pi.pointerInfo.pointerFlags & PointerFlags.InContact) != 0;
        var b = PenButtons.None;
        if ((pi.penFlags & PenFlags.Barrel) != 0) b |= PenButtons.Barrel;
        if ((pi.penFlags & PenFlags.Eraser) != 0) b |= PenButtons.Eraser;
        if ((pi.penFlags & PenFlags.Inverted) != 0) b |= PenButtons.Inverted;
        return new PenSample
        {
            X = (ushort)Math.Round(nx * 65535),
            Y = (ushort)Math.Round(ny * 65535),
            Pressure = (ushort)((pi.penMask & PenMask.Pressure) != 0 ? Math.Min(1024u, pi.pressure) : (contact ? 512u : 0u)),
            TiltX = (sbyte)((pi.penMask & PenMask.TiltX) != 0 ? Math.Clamp(pi.tiltX, -90, 90) : 0),
            TiltY = (sbyte)((pi.penMask & PenMask.TiltY) != 0 ? Math.Clamp(pi.tiltY, -90, 90) : 0),
            Rotation = (ushort)((pi.penMask & PenMask.Rotation) != 0 ? pi.rotation % 360 : 0),
            Buttons = b,
        };
    }

    private void EmitPen(PenPhase phase, PenSample s)
    {
        s.Phase = phase;
        _lastPen = s;
        _lastPenSentMs = Clock.Ms;
        Pen?.Invoke(s);
    }

    /// <summary>
    /// Da chiamare periodicamente (es. ogni 100 ms): se la penna è ferma, ripete l'ultimo stato
    /// così il PC sa che è ancora lì; se Windows non manda più nulla da tempo, la rilascia.
    /// </summary>
    public void Keepalive()
    {
        lock (_gate)
        {
            if (!PenActive) return;
            double now = Clock.Ms;
            if (now - _lastPenSeenMs > 3000)
            {
                if (_penCaptured) { _penCaptured = false; EmitPen(PenPhase.Up, _lastPen); }
                _penHovering = false;
                EmitPen(PenPhase.Leave, _lastPen);
                return;
            }
            if (now - _lastPenSentMs > 150)
                EmitPen(_penCaptured ? PenPhase.Move : PenPhase.Hover, _lastPen);
        }
    }

    private bool HandleTouch(int msg, uint id)
    {
        if (!Win32.GetPointerTouchInfo(id, out var ti)) return false;
        var pt = ti.pointerInfo.ptPixelLocation;
        Win32.ScreenToClient(_hwnd, ref pt);

        lock (_gate)
        {
            bool tracked = _touchIds.ContainsKey(id);
            if (msg == Win32.WM_POINTERDOWN && IsOverUi(pt.X, pt.Y)) _touchOnUi.Add(id);
            if (_touchOnUi.Contains(id))
            {
                if (msg is Win32.WM_POINTERUP or Win32.WM_POINTERCAPTURECHANGED) _touchOnUi.Remove(id);
                return false; // dito sulla barra strumenti: lo gestisce WPF
            }

            // Modalità solo penna, o palmo: il contatto non arriva al PC.
            bool blocked = !TouchEnabled || (PalmRejection && IsPalm(ti));
            if (blocked && !tracked)
            {
                if (TouchEnabled && msg == Win32.WM_POINTERDOWN) PalmRejected++;
                return true;
            }

            var (vx, vy, vw, vh) = VideoRect();
            var c = new TouchContact
            {
                X = (ushort)Math.Round(Math.Clamp((pt.X - vx) / (double)Math.Max(1, vw - 1), 0, 1) * 65535),
                Y = (ushort)Math.Round(Math.Clamp((pt.Y - vy) / (double)Math.Max(1, vh - 1), 0, 1) * 65535),
            };

            switch (msg)
            {
                case Win32.WM_POINTERDOWN:
                    bool inside = pt.X >= vx && pt.Y >= vy && pt.X < vx + vw && pt.Y < vy + vh;
                    if (!inside || blocked) return true;
                    c.Id = _nextTouchId++;
                    _touchIds[id] = c.Id;
                    c.Phase = TouchPhase.Down;
                    Touch?.Invoke(c);
                    return true;
                case Win32.WM_POINTERUPDATE:
                    if (!tracked) return true;
                    c.Id = _touchIds[id];
                    if (blocked)
                    {
                        // La penna è entrata in gioco: annullo il dito.
                        c.Phase = TouchPhase.Cancel;
                        _touchIds.Remove(id);
                    }
                    else c.Phase = TouchPhase.Move;
                    Touch?.Invoke(c);
                    return true;
                case Win32.WM_POINTERUP:
                case Win32.WM_POINTERCAPTURECHANGED:
                    if (!tracked) return true;
                    c.Id = _touchIds[id];
                    c.Phase = msg == Win32.WM_POINTERUP ? TouchPhase.Up : TouchPhase.Cancel;
                    _touchIds.Remove(id);
                    Touch?.Invoke(c);
                    return true;
                default:
                    return true;
            }
        }
    }

    /// <summary>
    /// Riconosce il palmo con tre criteri: penna vicina allo schermo (o usata da poco),
    /// area di contatto troppo grande, contatto non "intenzionale" secondo il digitalizzatore.
    /// </summary>
    private bool IsPalm(in POINTER_TOUCH_INFO ti)
    {
        if (PenActive || Clock.Ms - _lastPenSeenMs < 400) return true;
        bool confident = (ti.pointerInfo.pointerFlags & PointerFlags.Confidence) != 0;
        if (confident) _confidenceSeen = true;
        else if (_confidenceSeen) return true;
        if ((ti.touchMask & TouchMask.ContactArea) != 0)
        {
            double wMm = ti.rcContact.Width * _mmPerPx, hMm = ti.rcContact.Height * _mmPerPx;
            if (Math.Max(wMm, hMm) > 22) return true;
        }
        return false;
    }

    public void Dispose()
    {
        if (_oldProc != IntPtr.Zero)
        {
            Win32.SetWindowLongPtr(_hwnd, Win32.GWLP_WNDPROC, _oldProc);
            _oldProc = IntPtr.Zero;
        }
    }
}
