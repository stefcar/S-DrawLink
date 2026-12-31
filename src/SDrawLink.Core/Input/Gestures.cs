using SDrawLink.Common;
using SDrawLink.Protocol;

namespace SDrawLink.Input;

/// <summary>
/// Traduce i gesti delle dita in azioni del mouse, per i programmi che non gestiscono il touch:
/// tocco = clic, tieni premuto = clic destro, un dito che scorre = scorrimento,
/// due dita = scorrimento, pizzico = zoom (Ctrl + rotellina).
/// Le coordinate sono normalizzate 0..65535 sull'area video; pxPerUnit converte in pixel del Surface.
/// </summary>
public sealed class GestureTranslator
{
    private sealed class Finger { public double X, Y, StartX, StartY; public double DownMs; }

    private readonly Dictionary<byte, Finger> _fingers = new();
    private bool _moved, _multi, _longPressDone;
    private double _lastPinchDist, _lastCx, _lastCy;
    private double _accWheelX, _accWheelY, _accZoom;

    /// <summary>Pixel del Surface per unità normalizzata (orizzontale, verticale).</summary>
    public double PxPerUnitX { get; set; } = 2880 / 65535.0;
    public double PxPerUnitY { get; set; } = 1920 / 65535.0;

    public event Action<MouseAction, ushort, ushort, int>? Action;

    private const double TapMovePx = 14;
    private const double LongPressMs = 650;
    private const double PxPerNotch = 40;     // 40 px di trascinamento = uno scatto di rotellina

    public void OnTouch(in TouchContact c)
    {
        double now = Clock.Ms;
        switch (c.Phase)
        {
            case TouchPhase.Down:
                _fingers[c.Id] = new Finger { X = c.X, Y = c.Y, StartX = c.X, StartY = c.Y, DownMs = now };
                if (_fingers.Count == 1) { _moved = false; _multi = false; _longPressDone = false; _accWheelX = _accWheelY = _accZoom = 0; }
                else
                {
                    _multi = true;
                    (_lastCx, _lastCy, _lastPinchDist) = Centroid();
                }
                break;

            case TouchPhase.Move:
                if (!_fingers.TryGetValue(c.Id, out var f)) return;
                double dxPx = (c.X - f.X) * PxPerUnitX, dyPx = (c.Y - f.Y) * PxPerUnitY;
                f.X = c.X; f.Y = c.Y;
                if (!_moved && Dist((f.X - f.StartX) * PxPerUnitX, (f.Y - f.StartY) * PxPerUnitY) > TapMovePx) _moved = true;

                if (_fingers.Count >= 2)
                {
                    var (cx, cy, dist) = Centroid();
                    // Zoom: variazione relativa della distanza tra le dita.
                    if (_lastPinchDist > 1)
                    {
                        _accZoom += Math.Log(dist / _lastPinchDist) / Math.Log(1.12) * 120; // 12% = uno scatto
                        int notches = (int)(_accZoom / 120);
                        if (notches != 0)
                        {
                            Emit(MouseAction.CtrlWheel, cx, cy, notches * 120);
                            _accZoom -= notches * 120;
                        }
                    }
                    // Scorrimento con due dita, solo se le dita si muovono insieme (non durante il pizzico).
                    bool pinching = _lastPinchDist > 1 && Math.Abs(dist / _lastPinchDist - 1) > 0.015;
                    if (!pinching) Scroll((cx - _lastCx) * PxPerUnitX, (cy - _lastCy) * PxPerUnitY, cx, cy);
                    _lastCx = cx; _lastCy = cy; _lastPinchDist = dist;
                }
                else if (_moved && !_multi && !_longPressDone)
                {
                    Scroll(dxPx, dyPx, f.X, f.Y);
                }
                break;

            case TouchPhase.Up:
            case TouchPhase.Cancel:
                if (!_fingers.Remove(c.Id, out var up)) return;
                if (c.Phase == TouchPhase.Up && _fingers.Count == 0 && !_multi && !_moved && !_longPressDone && now - up.DownMs < LongPressMs)
                {
                    Emit(MouseAction.LeftDown, up.X, up.Y, 0);
                    Emit(MouseAction.LeftUp, up.X, up.Y, 0);
                }
                if (_fingers.Count >= 2) (_lastCx, _lastCy, _lastPinchDist) = Centroid();
                break;
        }
    }

    /// <summary>Da chiamare periodicamente: riconosce il "tieni premuto" (clic destro).</summary>
    public void Tick()
    {
        if (_fingers.Count != 1 || _multi || _moved || _longPressDone) return;
        var f = _fingers.Values.First();
        if (Clock.Ms - f.DownMs >= LongPressMs)
        {
            _longPressDone = true;
            Emit(MouseAction.RightClick, f.X, f.Y, 0);
        }
    }

    private void Scroll(double dxPx, double dyPx, double x, double y)
    {
        // Il contenuto segue il dito: dito in alto = scorri in basso.
        _accWheelY += dyPx / PxPerNotch * 120;
        _accWheelX -= dxPx / PxPerNotch * 120;
        int vy = (int)_accWheelY, vx = (int)_accWheelX;
        if (Math.Abs(vy) >= 30) { Emit(MouseAction.Wheel, x, y, vy); _accWheelY -= vy; }
        if (Math.Abs(vx) >= 30) { Emit(MouseAction.HWheel, x, y, vx); _accWheelX -= vx; }
    }

    private (double X, double Y, double Dist) Centroid()
    {
        var a = _fingers.Values.ElementAt(0);
        var b = _fingers.Values.ElementAt(1);
        return ((a.X + b.X) / 2, (a.Y + b.Y) / 2, Dist((a.X - b.X) * PxPerUnitX, (a.Y - b.Y) * PxPerUnitY));
    }

    private static double Dist(double dx, double dy) => Math.Sqrt(dx * dx + dy * dy);

    private void Emit(MouseAction a, double x, double y, int value) =>
        Action?.Invoke(a, (ushort)Math.Clamp(x, 0, 65535), (ushort)Math.Clamp(y, 0, 65535), value);

    public void Reset() => _fingers.Clear();
}
