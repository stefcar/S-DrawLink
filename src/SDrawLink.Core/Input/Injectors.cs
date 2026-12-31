using System.Runtime.InteropServices;
using SDrawLink.Common;
using SDrawLink.Native;
using SDrawLink.Protocol;
using static SDrawLink.Common.Lingua;

namespace SDrawLink.Input;

/// <summary>Impostazioni della penna applicate sul PC.</summary>
public sealed class PenSettings
{
    public bool Pressure { get; set; } = true;
    public bool Tilt { get; set; } = true;
    public bool Hover { get; set; } = true;
    public bool PalmRejection { get; set; } = true;
    /// <summary>Curva di pressione: &lt;1 più morbida, &gt;1 più dura.</summary>
    public double PressureCurve { get; set; } = 1.0;
}

/// <summary>
/// Inietta penna e touch nel PC come se fossero dispositivi reali (Windows Ink),
/// con pressione, inclinazione, rotazione, gomma e pulsante laterale.
/// </summary>
public sealed class PointerInjector : IDisposable
{
    private IntPtr _pen;
    private IntPtr _touch;
    private readonly POINTER_TYPE_INFO[] _penBuf = new POINTER_TYPE_INFO[1];
    private readonly POINTER_TYPE_INFO[] _touchBuf = new POINTER_TYPE_INFO[InputPacket.MaxTouch];
    private readonly Dictionary<byte, (uint Slot, int X, int Y)> _touches = new();
    private readonly bool[] _slotUsed = new bool[InputPacket.MaxTouch];

    private bool _penInRange;
    private bool _penInContact;
    private int _lastX, _lastY;
    private double _lastPenMs;

    public PenSettings Settings { get; set; } = new();
    public string? Error { get; private set; }

    /// <summary>Rettangolo del monitor di destinazione in coordinate desktop (pixel fisici).</summary>
    public RECT Target { get; set; }

    /// <summary>
    /// Angolo in alto a sinistra del desktop virtuale (tutti i monitor insieme).
    /// L'iniezione sintetica vuole coordinate misurate da quest'angolo, non dall'origine del monitor principale:
    /// con un monitor a sinistra o sopra il principale le coordinate desktop sarebbero negative.
    /// </summary>
    public POINT VirtualOrigin { get; set; }

    public PointerInjector()
    {
        try
        {
            _pen = Win32.CreateSyntheticPointerDevice(PointerInputType.Pen, 1, Win32.POINTER_FEEDBACK_DEFAULT);
            if (_pen == IntPtr.Zero) Error = Tr("Iniezione penna non disponibile (errore {0}). Serve Windows 10 1809 o successivo.", Marshal.GetLastWin32Error());
            _touch = Win32.CreateSyntheticPointerDevice(PointerInputType.Touch, InputPacket.MaxTouch, Win32.POINTER_FEEDBACK_DEFAULT);
            if (_touch == IntPtr.Zero) Log.Warn($"Iniezione touch non disponibile (errore {Marshal.GetLastWin32Error()})");
        }
        catch (EntryPointNotFoundException)
        {
            Error = Tr("Questa versione di Windows non supporta l'iniezione della penna (serve Windows 10 1809 o successivo).");
        }
        if (Error != null) Log.Error(Error);
    }

    private (int X, int Y) ToScreen(ushort nx, ushort ny)
    {
        var t = Target;
        int x = t.Left + (int)Math.Round(nx / 65535.0 * (t.Width - 1));
        int y = t.Top + (int)Math.Round(ny / 65535.0 * (t.Height - 1));
        return (x - VirtualOrigin.X, y - VirtualOrigin.Y);
    }

    public void Pen(in PenSample s)
    {
        if (_pen == IntPtr.Zero) return;
        _lastPenMs = Clock.Ms;
        var (x, y) = ToScreen(s.X, s.Y);
        _lastX = x; _lastY = y;

        PointerFlags flags;
        switch (s.Phase)
        {
            case PenPhase.Hover:
                if (!Settings.Hover && !_penInContact) return;
                flags = PointerFlags.InRange | PointerFlags.Update;
                _penInRange = true;
                break;
            case PenPhase.Down:
                if (_penInContact) return; // duplicato
                flags = PointerFlags.InRange | PointerFlags.InContact | PointerFlags.FirstButton | PointerFlags.Down;
                _penInRange = true; _penInContact = true;
                break;
            case PenPhase.Move:
                if (!_penInContact)
                {
                    // Il "down" è andato perso: lo ricreo.
                    InjectPen(x, y, s, PointerFlags.InRange | PointerFlags.InContact | PointerFlags.FirstButton | PointerFlags.Down);
                    _penInRange = _penInContact = true;
                }
                flags = PointerFlags.InRange | PointerFlags.InContact | PointerFlags.FirstButton | PointerFlags.Update;
                break;
            case PenPhase.Up:
                if (!_penInContact) return; // duplicato
                flags = PointerFlags.InRange | PointerFlags.Up;
                _penInContact = false;
                break;
            case PenPhase.Leave:
                if (_penInContact) InjectPen(x, y, s, PointerFlags.InRange | PointerFlags.Up);
                if (!_penInRange && !_penInContact) return;
                flags = PointerFlags.Update; // fuori portata
                _penInRange = _penInContact = false;
                break;
            default:
                return;
        }
        InjectPen(x, y, s, flags);
    }

    private bool InjectPen(int x, int y, in PenSample s, PointerFlags flags, bool retry = false)
    {
        ref var info = ref _penBuf[0];
        info = default;
        info.type = PointerInputType.Pen;
        info.penInfo.pointerInfo.pointerType = PointerInputType.Pen;
        info.penInfo.pointerInfo.pointerId = 0;
        info.penInfo.pointerInfo.pointerFlags = flags;
        info.penInfo.pointerInfo.ptPixelLocation = new POINT(x, y);

        var pf = PenFlags.None;
        if ((s.Buttons & PenButtons.Barrel) != 0) pf |= PenFlags.Barrel;
        if ((s.Buttons & PenButtons.Eraser) != 0) pf |= PenFlags.Eraser;
        if ((s.Buttons & PenButtons.Inverted) != 0) pf |= PenFlags.Inverted;
        info.penInfo.penFlags = pf;
        if ((pf & PenFlags.Barrel) != 0 && (flags & PointerFlags.InContact) != 0)
            info.penInfo.pointerInfo.pointerFlags |= PointerFlags.SecondButton;

        info.penInfo.penMask = PenMask.Pressure | PenMask.Rotation | PenMask.TiltX | PenMask.TiltY;
        uint pressure = 0;
        if ((flags & PointerFlags.InContact) != 0)
        {
            if (!Settings.Pressure) pressure = 512;
            else
            {
                double p = Math.Clamp(s.Pressure / 1024.0, 0, 1);
                if (Math.Abs(Settings.PressureCurve - 1.0) > 0.01) p = Math.Pow(p, Settings.PressureCurve);
                pressure = (uint)Math.Clamp(Math.Round(p * 1024), 1, 1024);
            }
        }
        info.penInfo.pressure = pressure;
        info.penInfo.rotation = s.Rotation % 360u;
        info.penInfo.tiltX = Settings.Tilt ? s.TiltX : 0;
        info.penInfo.tiltY = Settings.Tilt ? s.TiltY : 0;

        if (Win32.InjectSyntheticPointerInput(_pen, _penBuf, 1)) return true;
        int err = Marshal.GetLastWin32Error();

        // Errore 87: Windows ha annullato il contatto della penna "virtuale" (es. il mouse vero si è mosso,
        // o una finestra ha cambiato il fuoco). Ristabilisco il contatto e il tratto continua senza interruzioni.
        if (err == 87 && (flags & PointerFlags.Update) != 0 && (flags & PointerFlags.InContact) != 0 && !retry)
        {
            InjectPen(x, y, s, PointerFlags.InRange | PointerFlags.Update, retry: true);
            if (InjectPen(x, y, s, PointerFlags.InRange | PointerFlags.InContact | PointerFlags.FirstButton | PointerFlags.Down, retry: true))
            {
                _recovered++;
                return true;
            }
        }
        if (!retry && Clock.Ms - _lastErrorLog > 1000)
        {
            _lastErrorLog = Clock.Ms;
            Log.Warn($"InjectSyntheticPointerInput (penna) errore {err} flags={flags} (contatti ristabiliti finora: {_recovered})");
        }
        return false;
    }

    private double _lastErrorLog;
    private int _recovered;

    public void Touch(ReadOnlySpan<TouchContact> contacts)
    {
        if (_touch == IntPtr.Zero) return;
        // Ogni iniezione deve contenere TUTTI i contatti attivi.
        var phases = new Dictionary<byte, TouchPhase>();
        foreach (var c in contacts)
        {
            var (x, y) = ToScreen(c.X, c.Y);
            if (c.Phase == TouchPhase.Down && !_touches.ContainsKey(c.Id))
            {
                int slot = Array.IndexOf(_slotUsed, false);
                if (slot < 0) continue;
                _slotUsed[slot] = true;
                _touches[c.Id] = ((uint)slot, x, y);
            }
            else if (_touches.TryGetValue(c.Id, out var t))
            {
                _touches[c.Id] = (t.Slot, x, y);
            }
            else continue;
            phases[c.Id] = c.Phase;
        }
        InjectTouches(phases);
    }

    private void InjectTouches(Dictionary<byte, TouchPhase> phases)
    {
        int n = 0;
        var ended = new List<byte>();
        foreach (var (id, t) in _touches)
        {
            if (n >= _touchBuf.Length) break;
            phases.TryGetValue(id, out var phase);
            PointerFlags flags = phase switch
            {
                TouchPhase.Down => PointerFlags.Down | PointerFlags.InRange | PointerFlags.InContact,
                TouchPhase.Up => PointerFlags.Up,
                TouchPhase.Cancel => PointerFlags.Up | PointerFlags.Canceled,
                _ => PointerFlags.Update | PointerFlags.InRange | PointerFlags.InContact,
            };
            if (phase is TouchPhase.Up or TouchPhase.Cancel) ended.Add(id);

            ref var info = ref _touchBuf[n++];
            info = default;
            info.type = PointerInputType.Touch;
            info.touchInfo.pointerInfo.pointerType = PointerInputType.Touch;
            info.touchInfo.pointerInfo.pointerId = t.Slot;
            info.touchInfo.pointerInfo.pointerFlags = flags;
            info.touchInfo.pointerInfo.ptPixelLocation = new POINT(t.X, t.Y);
            info.touchInfo.touchMask = TouchMask.ContactArea;
            info.touchInfo.rcContact = new RECT { Left = t.X - 2, Top = t.Y - 2, Right = t.X + 2, Bottom = t.Y + 2 };
        }
        if (n > 0 && !Win32.InjectSyntheticPointerInput(_touch, _touchBuf, (uint)n))
            Log.Warn($"InjectSyntheticPointerInput (touch) errore {Marshal.GetLastWin32Error()}");
        foreach (var id in ended)
        {
            _slotUsed[_touches[id].Slot] = false;
            _touches.Remove(id);
        }
    }

    /// <summary>Sicurezza: se il Surface smette di mandare dati, rilascia penna e dita.</summary>
    public void Watchdog()
    {
        double idle = Clock.Ms - _lastPenMs;
        if (_penInContact && idle > 1500)
        {
            Log.Warn("Penna senza dati da 1,5 s: rilascio forzato");
            Pen(new PenSample { Phase = PenPhase.Leave, X = 0, Y = 0 });
        }
        else if (_penInRange && !_penInContact && idle > 600)
        {
            var s = new PenSample { Phase = PenPhase.Leave };
            InjectPen(_lastX, _lastY, s, PointerFlags.Update);
            _penInRange = false;
        }
    }

    public void ReleaseAll()
    {
        if (_penInContact || _penInRange)
        {
            var s = new PenSample { Phase = PenPhase.Leave };
            if (_penInContact) InjectPen(_lastX, _lastY, s, PointerFlags.InRange | PointerFlags.Up);
            InjectPen(_lastX, _lastY, s, PointerFlags.Update);
            _penInRange = _penInContact = false;
        }
        if (_touches.Count > 0)
        {
            var phases = _touches.Keys.ToDictionary(k => k, _ => TouchPhase.Cancel);
            InjectTouches(phases);
        }
    }

    public void Dispose()
    {
        try { ReleaseAll(); } catch { }
        if (_pen != IntPtr.Zero) { Win32.DestroySyntheticPointerDevice(_pen); _pen = IntPtr.Zero; }
        if (_touch != IntPtr.Zero) { Win32.DestroySyntheticPointerDevice(_touch); _touch = IntPtr.Zero; }
    }
}

/// <summary>Tasti inviati dal Surface (tastiera, modificatori, scorciatoie).</summary>
public static class KeyboardInjector
{
    private static readonly HashSet<ushort> Extended = new()
    {
        0x21, 0x22, 0x23, 0x24, 0x25, 0x26, 0x27, 0x28, // PgUp PgDn End Home frecce
        0x2D, 0x2E, // Ins Del
        0x5B, 0x5C, 0x5D, // Win sx/dx, menu
        0xA3, 0xA5, // Ctrl dx, Alt dx
        0x6F, 0x90, // / tastierino, NumLock
    };

    public static void Key(ushort vk, bool down)
    {
        var input = new INPUT[1];
        input[0].type = Win32.INPUT_KEYBOARD;
        input[0].ki.wVk = vk;
        input[0].ki.wScan = (ushort)Win32.MapVirtualKeyW(vk, 0);
        input[0].ki.dwFlags = (down ? 0 : Win32.KEYEVENTF_KEYUP) | (Extended.Contains(vk) ? Win32.KEYEVENTF_EXTENDEDKEY : 0);
        if (Win32.SendInput(1, input, Marshal.SizeOf<INPUT>()) == 0)
            Log.Warn($"SendInput VK {vk:X2} errore {Marshal.GetLastWin32Error()}");
    }

    public static void Tap(params ushort[] chord)
    {
        foreach (var k in chord) Key(k, true);
        for (int i = chord.Length - 1; i >= 0; i--) Key(chord[i], false);
    }

    public const ushort VK_CONTROL = 0x11, VK_SHIFT = 0x10, VK_MENU = 0x12, VK_Z = 0x5A, VK_Y = 0x59;
}


/// <summary>Mouse simulato: serve ai gesti delle dita tradotti (tocco = clic, pizzico = zoom…).</summary>
public sealed class MouseInjector
{
    /// <summary>Monitor di destinazione e desktop virtuale completo, in pixel fisici.</summary>
    public RECT Target { get; set; }
    public RECT Virtual { get; set; }

    public void Do(MouseAction action, ushort nx, ushort ny, int value)
    {
        var t = Target;
        int x = t.Left + (int)Math.Round(nx / 65535.0 * (t.Width - 1));
        int y = t.Top + (int)Math.Round(ny / 65535.0 * (t.Height - 1));
        var v = Virtual;
        // Coordinate assolute normalizzate 0..65535 sull'intero desktop virtuale.
        int ax = (int)Math.Round((x - v.Left) * 65535.0 / Math.Max(1, v.Width - 1));
        int ay = (int)Math.Round((y - v.Top) * 65535.0 / Math.Max(1, v.Height - 1));
        const uint abs = Win32.MOUSEEVENTF_MOVE | Win32.MOUSEEVENTF_ABSOLUTE | Win32.MOUSEEVENTF_VIRTUALDESK;

        switch (action)
        {
            case MouseAction.Move: Send(Mouse(ax, ay, abs, 0)); break;
            case MouseAction.LeftDown: Send(Mouse(ax, ay, abs, 0), Mouse(0, 0, Win32.MOUSEEVENTF_LEFTDOWN, 0)); break;
            case MouseAction.LeftUp: Send(Mouse(ax, ay, abs, 0), Mouse(0, 0, Win32.MOUSEEVENTF_LEFTUP, 0)); break;
            case MouseAction.RightClick:
                Send(Mouse(ax, ay, abs, 0), Mouse(0, 0, Win32.MOUSEEVENTF_RIGHTDOWN, 0), Mouse(0, 0, Win32.MOUSEEVENTF_RIGHTUP, 0));
                break;
            case MouseAction.Wheel: Send(Mouse(ax, ay, abs, 0), Mouse(0, 0, Win32.MOUSEEVENTF_WHEEL, value)); break;
            case MouseAction.HWheel: Send(Mouse(ax, ay, abs, 0), Mouse(0, 0, Win32.MOUSEEVENTF_HWHEEL, value)); break;
            case MouseAction.CtrlWheel:
                KeyboardInjector.Key(KeyboardInjector.VK_CONTROL, true);
                Send(Mouse(ax, ay, abs, 0), Mouse(0, 0, Win32.MOUSEEVENTF_WHEEL, value));
                KeyboardInjector.Key(KeyboardInjector.VK_CONTROL, false);
                break;
        }
    }

    private static INPUT Mouse(int dx, int dy, uint flags, int data)
    {
        var i = new INPUT { type = Win32.INPUT_MOUSE };
        i.mi.dx = dx;
        i.mi.dy = dy;
        i.mi.dwFlags = flags;
        i.mi.mouseData = unchecked((uint)data);
        return i;
    }

    private static void Send(params INPUT[] inputs)
    {
        if (Win32.SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>()) == 0)
            Log.Warn($"SendInput (mouse) errore {Marshal.GetLastWin32Error()}");
    }
}
