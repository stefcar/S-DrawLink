using System.Runtime.InteropServices;
using SDrawLink.Common;
using SDrawLink.Protocol;

namespace SDrawLink.Client;

/// <summary>Finestra figlia Win32 in cui viene mostrato il video (fuori dal compositore di WPF).</summary>
public static class NativeVideoWindow
{
    private const string ClassName = "SDrawLinkVideoWindow";
    private static bool _registered;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WNDCLASSEX
    {
        public uint cbSize, style;
        public IntPtr lpfnWndProc;
        public int cbClsExtra, cbWndExtra;
        public IntPtr hInstance, hIcon, hCursor, hbrBackground;
        public string? lpszMenuName;
        public string lpszClassName;
        public IntPtr hIconSm;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern ushort RegisterClassExW(ref WNDCLASSEX wc);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateWindowExW(uint exStyle, string cls, string name, uint style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr inst, IntPtr param);
    [DllImport("user32.dll")] public static extern bool DestroyWindow(IntPtr hwnd);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandleW(string? name);
    [DllImport("kernel32.dll", CharSet = CharSet.Ansi)] private static extern IntPtr GetProcAddress(IntPtr module, string name);
    [DllImport("gdi32.dll")] private static extern IntPtr GetStockObject(int obj);
    [DllImport("user32.dll")] private static extern IntPtr LoadCursorW(IntPtr inst, IntPtr name);

    public static IntPtr Create(IntPtr parent, int w, int h)
    {
        IntPtr inst = GetModuleHandleW(null);
        if (!_registered)
        {
            var wc = new WNDCLASSEX
            {
                cbSize = (uint)Marshal.SizeOf<WNDCLASSEX>(),
                style = 0,
                lpfnWndProc = GetProcAddress(GetModuleHandleW("user32.dll"), "DefWindowProcW"),
                hInstance = inst,
                hCursor = LoadCursorW(IntPtr.Zero, new IntPtr(32512)), // freccia
                hbrBackground = GetStockObject(4), // BLACK_BRUSH
                lpszClassName = ClassName,
            };
            if (RegisterClassExW(ref wc) == 0 && Marshal.GetLastWin32Error() != 1410 /* già registrata */)
                throw new InvalidOperationException($"RegisterClassEx errore {Marshal.GetLastWin32Error()}");
            _registered = true;
        }
        const uint WS_CHILD = 0x40000000, WS_VISIBLE = 0x10000000, WS_CLIPSIBLINGS = 0x04000000, WS_CLIPCHILDREN = 0x02000000;
        IntPtr hwnd = CreateWindowExW(0, ClassName, "", WS_CHILD | WS_VISIBLE | WS_CLIPSIBLINGS | WS_CLIPCHILDREN,
            0, 0, Math.Max(1, w), Math.Max(1, h), parent, IntPtr.Zero, inst, IntPtr.Zero);
        if (hwnd == IntPtr.Zero) throw new InvalidOperationException($"CreateWindowEx errore {Marshal.GetLastWin32Error()}");
        return hwnd;
    }
}

/// <summary>Buffer immagine BGRA per il decoder; la memoria la fornisce un allocatore (DIB per la visualizzazione).</summary>
public sealed class FrameBuffer
{
    public IntPtr Data;
    public int Width, Height, Stride;
    public double CaptureMs;
    public uint InputSeq;      // ultimo input del Surface già applicato sul PC quando il fotogramma è stato catturato
    public object? Native;     // dati dell'allocatore (es. DIB e DC di memoria)
}

public interface IFrameAllocator
{
    void Allocate(FrameBuffer fb, int w, int h);
    void Free(FrameBuffer fb);
}

/// <summary>
/// Mostra il video in una finestra Win32 con GDI, da un thread dedicato: il fotogramma arriva sullo schermo
/// appena decodificato, senza passare dal thread dell'interfaccia né dal compositore di WPF.
/// Disegna anche l'"inchiostro anticipato": il tratto della penna appare subito sul Surface e sparisce
/// quando l'immagine vera del PC lo ha raggiunto.
/// </summary>
public sealed class GdiPresenter : IFrameAllocator, IDisposable
{
    // ---------------- GDI ----------------
    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFOHEADER
    {
        public uint biSize; public int biWidth, biHeight; public ushort biPlanes, biBitCount;
        public uint biCompression, biSizeImage; public int biXPelsPerMeter, biYPelsPerMeter; public uint biClrUsed, biClrImportant;
    }
    [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hwnd, IntPtr hdc);
    [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr hwnd, out RECT rc);
    [DllImport("user32.dll")] private static extern int FillRect(IntPtr hdc, ref RECT rc, IntPtr brush);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr hdc);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr hdc);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr hdc, IntPtr obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr obj);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateDIBSection(IntPtr hdc, ref BITMAPINFOHEADER bmi, uint usage, out IntPtr bits, IntPtr section, uint offset);
    [DllImport("gdi32.dll")] private static extern bool BitBlt(IntPtr dst, int x, int y, int w, int h, IntPtr src, int sx, int sy, uint rop);
    [DllImport("gdi32.dll")] private static extern bool GdiFlush();
    [DllImport("gdi32.dll")] private static extern IntPtr GetStockObject(int obj);

    // ---------------- GDI+ (API piatta) ----------------
    [StructLayout(LayoutKind.Sequential)] private struct GdiplusStartupInput { public uint GdiplusVersion; public IntPtr DebugEventCallback; public int SuppressBackgroundThread, SuppressExternalCodecs; }
    [DllImport("gdiplus.dll")] private static extern int GdiplusStartup(out IntPtr token, ref GdiplusStartupInput input, IntPtr output);
    [DllImport("gdiplus.dll")] private static extern void GdiplusShutdown(IntPtr token);
    [DllImport("gdiplus.dll")] private static extern int GdipCreateFromHDC(IntPtr hdc, out IntPtr graphics);
    [DllImport("gdiplus.dll")] private static extern int GdipDeleteGraphics(IntPtr graphics);
    [DllImport("gdiplus.dll")] private static extern int GdipSetSmoothingMode(IntPtr graphics, int mode);
    [DllImport("gdiplus.dll")] private static extern int GdipCreatePen1(uint argb, float width, int unit, out IntPtr pen);
    [DllImport("gdiplus.dll")] private static extern int GdipDeletePen(IntPtr pen);
    [DllImport("gdiplus.dll")] private static extern int GdipSetPenWidth(IntPtr pen, float width);
    [DllImport("gdiplus.dll")] private static extern int GdipSetPenLineCap197819(IntPtr pen, int startCap, int endCap, int dashCap);
    [DllImport("gdiplus.dll")] private static extern int GdipDrawLine(IntPtr graphics, IntPtr pen, float x1, float y1, float x2, float y2);

    private sealed class Dib { public IntPtr Bitmap, Dc, Old; }

    private sealed class InkPoint
    {
        public ushort X, Y, Pressure;
        public uint Seq;
        public double Ms;
        public long AckFrame = -1;
    }

    private readonly IntPtr _hwnd;
    private readonly Func<FrameBuffer?> _takeFrame;
    private readonly AutoResetEvent _signal = new(false);
    private readonly object _inkGate = new();
    private readonly List<List<InkPoint>> _strokes = new();
    private List<InkPoint>? _currentStroke;
    private int _inkDrawnIndex;          // punti del tratto corrente già disegnati sul fotogramma attuale
    private volatile bool _running = true;
    private volatile bool _repaint = true;
    private volatile bool _frameReady;
    private IntPtr _gdipToken;
    private FrameBuffer? _current;
    private long _frameCounter;
    private int _lastW, _lastH, _lastFw, _lastFh;
    private readonly Thread _thread;

    /// <summary>Rettangolo del video nella finestra (pixel): letto dalla cattura della penna.</summary>
    public (int X, int Y, int W, int H) VideoRect { get; private set; } = (0, 0, 1, 1);
    public bool InkEnabled { get; set; } = true;
    /// <summary>Colore ARGB dell'inchiostro anticipato.</summary>
    public uint InkColor { get; set; } = 0xE0505A6E;
    public float InkWidth { get; set; } = 2.5f;
    /// <summary>Fotogrammi da attendere dopo che il PC ha ricevuto il punto, prima di cancellare l'inchiostro (tempo di disegno del programma).</summary>
    public int InkGraceFrames { get; set; } = 3;
    public bool HasFrame => _current != null;

    public GdiPresenter(IntPtr hwnd, Func<FrameBuffer?> takeFrame)
    {
        _hwnd = hwnd;
        _takeFrame = takeFrame;
        var input = new GdiplusStartupInput { GdiplusVersion = 1 };
        if (GdiplusStartup(out _gdipToken, ref input, IntPtr.Zero) != 0) _gdipToken = IntPtr.Zero;
        _thread = new Thread(Loop) { IsBackground = true, Name = "S-DrawLink present", Priority = ThreadPriority.Highest };
        _thread.Start();
    }

    public void SignalFrame() { _frameReady = true; _signal.Set(); }
    public void Repaint() { _repaint = true; _signal.Set(); }

    // ---------- allocatore di buffer (DIB) ----------
    public void Allocate(FrameBuffer fb, int w, int h)
    {
        Free(fb);
        var bmi = new BITMAPINFOHEADER
        {
            biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(), biWidth = w, biHeight = -h, // dall'alto in basso
            biPlanes = 1, biBitCount = 32, biCompression = 0,
        };
        IntPtr screen = GetDC(IntPtr.Zero);
        IntPtr bmp = CreateDIBSection(screen, ref bmi, 0, out IntPtr bits, IntPtr.Zero, 0);
        IntPtr dc = CreateCompatibleDC(screen);
        ReleaseDC(IntPtr.Zero, screen);
        if (bmp == IntPtr.Zero || dc == IntPtr.Zero) throw new OutOfMemoryException("CreateDIBSection non riuscita");
        var dib = new Dib { Bitmap = bmp, Dc = dc, Old = SelectObject(dc, bmp) };
        fb.Data = bits; fb.Width = w; fb.Height = h; fb.Stride = w * 4; fb.Native = dib;
    }

    public void Free(FrameBuffer fb)
    {
        if (fb.Native is Dib d)
        {
            SelectObject(d.Dc, d.Old);
            DeleteDC(d.Dc);
            DeleteObject(d.Bitmap);
        }
        fb.Native = null; fb.Data = IntPtr.Zero; fb.Width = fb.Height = 0;
    }

    // ---------- inchiostro anticipato ----------
    public void AddInk(uint seq, in PenSample s)
    {
        if (!InkEnabled) return;
        lock (_inkGate)
        {
            switch (s.Phase)
            {
                case PenPhase.Down:
                    _currentStroke = new List<InkPoint>();
                    _strokes.Add(_currentStroke);
                    _inkDrawnIndex = 0;
                    goto case PenPhase.Move;
                case PenPhase.Move:
                    // Con la gomma non disegno: il PC sta cancellando.
                    if (_currentStroke == null || (s.Buttons & (PenButtons.Eraser | PenButtons.Inverted)) != 0) return;
                    _currentStroke.Add(new InkPoint { X = s.X, Y = s.Y, Pressure = s.Pressure, Seq = seq, Ms = Clock.Ms });
                    break;
                case PenPhase.Up:
                case PenPhase.Leave:
                    _currentStroke = null;
                    return;
                default:
                    return;
            }
        }
        _signal.Set();
    }

    public void ClearInk()
    {
        lock (_inkGate) { _strokes.Clear(); _currentStroke = null; }
        _repaint = true;
        _signal.Set();
    }

    // ---------- ciclo di disegno ----------
    private void Loop()
    {
        while (_running)
        {
            _signal.WaitOne(100);
            if (!_running) break;
            try
            {
                IntPtr wdc = GetDC(_hwnd);
                try { Draw(wdc); }
                finally { ReleaseDC(_hwnd, wdc); }
            }
            catch (Exception ex) { Log.Error("Visualizzazione", ex); Thread.Sleep(100); }
        }
    }

    private void Draw(IntPtr wdc)
    {
        GetClientRect(_hwnd, out var rc);
        int ww = rc.Right, wh = rc.Bottom;

        bool newFrame = false;
        if (_frameReady)
        {
            _frameReady = false;
            var f = _takeFrame();
            if (f != null && f.Native is Dib) { _current = f; newFrame = true; _frameCounter++; }
        }
        var cur = _current;
        if (cur == null)
        {
            if (_repaint) { _repaint = false; FillRect(wdc, ref rc, GetStockObject(4)); }
            return;
        }

        int vx = (ww - cur.Width) / 2, vy = (wh - cur.Height) / 2;
        VideoRect = (vx, vy, cur.Width, cur.Height);
        bool layoutChanged = ww != _lastW || wh != _lastH || cur.Width != _lastFw || cur.Height != _lastFh;
        if (layoutChanged || _repaint)
        {
            _repaint = false;
            _lastW = ww; _lastH = wh; _lastFw = cur.Width; _lastFh = cur.Height;
            FillLetterbox(wdc, ww, wh, vx, vy, cur.Width, cur.Height);
            newFrame = true; // ridisegno tutto
        }

        var dib = (Dib)cur.Native!;
        if (newFrame)
        {
            ExpireInk(cur.InputSeq);
            DrawInk(dib.Dc, cur, all: true, out _);
            GdiFlush();
            BitBlt(wdc, vx, vy, cur.Width, cur.Height, dib.Dc, 0, 0, 0x00CC0020 /* SRCCOPY */);
        }
        else
        {
            // Solo inchiostro nuovo: disegno i punti nuovi sul fotogramma attuale e copio solo quella zona.
            if (DrawInk(dib.Dc, cur, all: false, out var dirty) && dirty.W > 0)
            {
                GdiFlush();
                BitBlt(wdc, vx + dirty.X, vy + dirty.Y, dirty.W, dirty.H, dib.Dc, dirty.X, dirty.Y, 0x00CC0020);
            }
        }
    }

    private static void FillLetterbox(IntPtr wdc, int ww, int wh, int vx, int vy, int fw, int fh)
    {
        IntPtr black = GetStockObject(4);
        var top = new RECT { Left = 0, Top = 0, Right = ww, Bottom = Math.Max(0, vy) };
        var bottom = new RECT { Left = 0, Top = Math.Min(wh, vy + fh), Right = ww, Bottom = wh };
        var left = new RECT { Left = 0, Top = vy, Right = Math.Max(0, vx), Bottom = vy + fh };
        var right = new RECT { Left = Math.Min(ww, vx + fw), Top = vy, Right = ww, Bottom = vy + fh };
        FillRect(wdc, ref top, black); FillRect(wdc, ref bottom, black);
        FillRect(wdc, ref left, black); FillRect(wdc, ref right, black);
    }

    /// <summary>
    /// Toglie l'inchiostro già "raggiunto" dal video: quando un fotogramma è stato catturato dopo che il PC
    /// ha ricevuto quel punto, e sono passati alcuni fotogrammi per dare tempo al programma di disegnarlo.
    /// </summary>
    private void ExpireInk(uint frameSeq)
    {
        lock (_inkGate)
        {
            double now = Clock.Ms;
            foreach (var stroke in _strokes)
                foreach (var p in stroke)
                    if (p.AckFrame < 0 && frameSeq != 0 && (int)(frameSeq - p.Seq) >= 0) p.AckFrame = _frameCounter;

            for (int i = _strokes.Count - 1; i >= 0; i--)
            {
                var stroke = _strokes[i];
                int remove = 0;
                // Si toglie dall'inizio del tratto; l'ultimo punto resta finché il tratto è in corso (serve per unire i segmenti).
                while (remove < stroke.Count && (stroke != _currentStroke || remove < stroke.Count - 1))
                {
                    var p = stroke[remove];
                    bool acked = p.AckFrame >= 0 && _frameCounter - p.AckFrame >= InkGraceFrames;
                    if (acked || now - p.Ms > 800) remove++;
                    else break;
                }
                if (remove > 0)
                {
                    stroke.RemoveRange(0, remove);
                    if (stroke == _currentStroke) _inkDrawnIndex = Math.Max(0, _inkDrawnIndex - remove);
                }
                if (stroke.Count == 0 && stroke != _currentStroke) _strokes.RemoveAt(i);
            }
        }
    }

    private bool DrawInk(IntPtr dc, FrameBuffer fb, bool all, out (int X, int Y, int W, int H) dirty)
    {
        dirty = default;
        if (_gdipToken == IntPtr.Zero) return false;
        List<(float X1, float Y1, float X2, float Y2, float W)> segs = new();
        lock (_inkGate)
        {
            if (all)
            {
                foreach (var stroke in _strokes) AddSegments(stroke, 0, fb, segs);
                if (_currentStroke != null) _inkDrawnIndex = Math.Max(0, _currentStroke.Count - 1);
            }
            else if (_currentStroke != null && _currentStroke.Count > 0)
            {
                AddSegments(_currentStroke, _inkDrawnIndex, fb, segs);
                _inkDrawnIndex = Math.Max(0, _currentStroke.Count - 1);
            }
        }
        if (segs.Count == 0) return false;

        if (GdipCreateFromHDC(dc, out IntPtr g) != 0) return false;
        GdipSetSmoothingMode(g, 4); // antialias
        GdipCreatePen1(InkColor, InkWidth, 2 /* pixel */, out IntPtr pen);
        GdipSetPenLineCap197819(pen, 2, 2, 2); // estremi arrotondati
        float minX = float.MaxValue, minY = float.MaxValue, maxX = float.MinValue, maxY = float.MinValue;
        foreach (var s in segs)
        {
            GdipSetPenWidth(pen, s.W);
            GdipDrawLine(g, pen, s.X1, s.Y1, s.X2, s.Y2);
            minX = Math.Min(minX, Math.Min(s.X1, s.X2) - s.W); maxX = Math.Max(maxX, Math.Max(s.X1, s.X2) + s.W);
            minY = Math.Min(minY, Math.Min(s.Y1, s.Y2) - s.W); maxY = Math.Max(maxY, Math.Max(s.Y1, s.Y2) + s.W);
        }
        GdipDeletePen(pen);
        GdipDeleteGraphics(g);

        int x0 = Math.Clamp((int)minX - 2, 0, fb.Width), y0 = Math.Clamp((int)minY - 2, 0, fb.Height);
        int x1 = Math.Clamp((int)maxX + 3, 0, fb.Width), y1 = Math.Clamp((int)maxY + 3, 0, fb.Height);
        dirty = (x0, y0, Math.Max(0, x1 - x0), Math.Max(0, y1 - y0));
        return true;
    }

    private void AddSegments(List<InkPoint> stroke, int from, FrameBuffer fb, List<(float, float, float, float, float)> segs)
    {
        float sx = (fb.Width - 1) / 65535f, sy = (fb.Height - 1) / 65535f;
        if (stroke.Count == 1 && from == 0)
        {
            var p = stroke[0];
            float w = Width(p.Pressure);
            segs.Add((p.X * sx, p.Y * sy, p.X * sx + 0.1f, p.Y * sy, w));
            return;
        }
        for (int i = Math.Max(1, from + 1); i < stroke.Count; i++)
        {
            var a = stroke[i - 1]; var b = stroke[i];
            segs.Add((a.X * sx, a.Y * sy, b.X * sx, b.Y * sy, Width(b.Pressure)));
        }
    }

    private float Width(ushort pressure) => InkWidth * (0.45f + 0.9f * Math.Clamp(pressure / 1024f, 0, 1));

    public void Dispose()
    {
        _running = false;
        _signal.Set();
        _thread.Join(500);
        if (_gdipToken != IntPtr.Zero) GdiplusShutdown(_gdipToken);
    }
}
