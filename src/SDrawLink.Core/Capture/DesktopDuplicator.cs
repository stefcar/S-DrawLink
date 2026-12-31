using System.Runtime.InteropServices;
using SDrawLink.Common;
using SDrawLink.Native;
using static SDrawLink.Common.Lingua;

namespace SDrawLink.Capture;

/// <summary>Un monitor collegato al PC, come lo vede DXGI.</summary>
public sealed class DxgiMonitor
{
    public int Index { get; init; }
    public int AdapterIndex { get; init; }
    public int OutputIndex { get; init; }
    public string DeviceName { get; init; } = "";
    public RECT Bounds { get; init; }      // coordinate desktop in pixel fisici
    public int Rotation { get; init; }     // DXGI_MODE_ROTATION
    public bool Primary => Bounds.Left == 0 && Bounds.Top == 0;
    public int Width => Bounds.Width;
    public int Height => Bounds.Height;
    public string Label => $"{(Primary ? Tr("Principale") : Tr("Monitor {0}", Index + 1))} · {Width}×{Height}";
}

public enum CaptureResult { NewFrame, Timeout, AccessLost, Error }

/// <summary>
/// Cattura dello schermo con la Desktop Duplication API (DXGI 1.2), tramite COM "a mano"
/// (indici vtable verificati sugli header ufficiali), così non servono librerie esterne.
/// </summary>
public sealed unsafe class DesktopDuplicator : IDisposable
{
    private static readonly Guid IID_IDXGIFactory1 = new("770aae78-f26f-4dba-a829-253c83d1b387");
    private static readonly Guid IID_IDXGIOutput1 = new("00cddea8-939b-4b83-a340-a685226666cc");
    private static readonly Guid IID_ID3D11Texture2D = new("6f15aaf2-d208-4e89-9ab4-489535d34f9c");

    private const int DXGI_ERROR_NOT_FOUND = unchecked((int)0x887A0002);
    private const int DXGI_ERROR_WAIT_TIMEOUT = unchecked((int)0x887A0027);
    private const int DXGI_ERROR_ACCESS_LOST = unchecked((int)0x887A0026);
    private const uint DXGI_FORMAT_B8G8R8A8_UNORM = 87;

    [DllImport("dxgi.dll")]
    private static extern int CreateDXGIFactory1(in Guid riid, out IntPtr factory);

    [DllImport("d3d11.dll")]
    private static extern int D3D11CreateDevice(IntPtr adapter, int driverType, IntPtr software, uint flags,
        IntPtr featureLevels, uint numFeatureLevels, uint sdkVersion, out IntPtr device, out int featureLevel, out IntPtr context);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DXGI_OUTPUT_DESC
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
        public RECT DesktopCoordinates;
        public int AttachedToDesktop;
        public int Rotation;
        public IntPtr Monitor;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DXGI_OUTDUPL_FRAME_INFO
    {
        public long LastPresentTime;
        public long LastMouseUpdateTime;
        public uint AccumulatedFrames;
        public int RectsCoalesced;
        public int ProtectedContentMaskedOut;
        public POINT PointerPosition;
        public int PointerVisible;
        public uint TotalMetadataBufferSize;
        public uint PointerShapeBufferSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D3D11_TEXTURE2D_DESC
    {
        public uint Width, Height, MipLevels, ArraySize, Format, SampleCount, SampleQuality, Usage, BindFlags, CPUAccessFlags, MiscFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D3D11_MAPPED_SUBRESOURCE
    {
        public IntPtr pData;
        public uint RowPitch;
        public uint DepthPitch;
    }

    // --- helper COM ---
    private static void* Fn(IntPtr obj, int index) => (*(void***)obj)[index];
    private static void Release(ref IntPtr p)
    {
        if (p == IntPtr.Zero) return;
        ((delegate* unmanaged[Stdcall]<IntPtr, uint>)Fn(p, 2))(p);
        p = IntPtr.Zero;
    }
    private static int QueryInterface(IntPtr p, in Guid iid, out IntPtr result)
    {
        fixed (Guid* g = &iid)
        {
            IntPtr r;
            int hr = ((delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)Fn(p, 0))(p, g, &r);
            result = r;
            return hr;
        }
    }

    private IntPtr _device, _context, _duplication, _staging;
    private bool _frameHeld;
    private bool _stagingValid;

    public DxgiMonitor Monitor { get; }
    public int Width { get; private set; }
    public int Height { get; private set; }

    /// <summary>Posizione del cursore del PC nell'ultimo fotogramma (pixel del monitor), visibile o no.</summary>
    public int CursorX { get; private set; }
    public int CursorY { get; private set; }
    public bool CursorVisible { get; private set; }

    /// <summary>Elenco dei monitor attivi, nell'ordine adattatore/uscita.</summary>
    public static List<DxgiMonitor> EnumerateMonitors()
    {
        var list = new List<DxgiMonitor>();
        if (CreateDXGIFactory1(IID_IDXGIFactory1, out IntPtr factory) < 0) return list;
        try
        {
            for (int a = 0; ; a++)
            {
                IntPtr adapter;
                int hr = ((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)Fn(factory, 12))(factory, (uint)a, &adapter);
                if (hr == DXGI_ERROR_NOT_FOUND || hr < 0) break;
                try
                {
                    for (int o = 0; ; o++)
                    {
                        IntPtr output;
                        hr = ((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)Fn(adapter, 7))(adapter, (uint)o, &output);
                        if (hr == DXGI_ERROR_NOT_FOUND || hr < 0) break;
                        try
                        {
                            var desc = GetOutputDesc(output);
                            if (desc.AttachedToDesktop != 0)
                                list.Add(new DxgiMonitor
                                {
                                    Index = list.Count, AdapterIndex = a, OutputIndex = o,
                                    DeviceName = desc.DeviceName, Bounds = desc.DesktopCoordinates, Rotation = desc.Rotation,
                                });
                        }
                        finally { Release(ref output); }
                    }
                }
                finally { Release(ref adapter); }
            }
        }
        finally { Release(ref factory); }
        // Il monitor principale per primo.
        return list.OrderByDescending(m => m.Primary).Select((m, i) => new DxgiMonitor
        {
            Index = i, AdapterIndex = m.AdapterIndex, OutputIndex = m.OutputIndex,
            DeviceName = m.DeviceName, Bounds = m.Bounds, Rotation = m.Rotation,
        }).ToList();
    }

    private static DXGI_OUTPUT_DESC GetOutputDesc(IntPtr output)
    {
        // DXGI_OUTPUT_DESC contiene una stringa: uso un buffer grezzo e lo converto.
        byte* buf = stackalloc byte[128];
        int hr = ((delegate* unmanaged[Stdcall]<IntPtr, byte*, int>)Fn(output, 7))(output, buf);
        if (hr < 0) throw new COMException("IDXGIOutput::GetDesc", hr);
        return Marshal.PtrToStructure<DXGI_OUTPUT_DESC>((IntPtr)buf);
    }

    public DesktopDuplicator(DxgiMonitor monitor)
    {
        Monitor = monitor;
        Init();
    }

    private void Init()
    {
        IntPtr factory = IntPtr.Zero, adapter = IntPtr.Zero, output = IntPtr.Zero, output1 = IntPtr.Zero;
        try
        {
            Check(CreateDXGIFactory1(IID_IDXGIFactory1, out factory), "CreateDXGIFactory1");
            IntPtr a;
            Check(((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)Fn(factory, 12))(factory, (uint)Monitor.AdapterIndex, &a), "EnumAdapters1");
            adapter = a;
            IntPtr o;
            Check(((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)Fn(adapter, 7))(adapter, (uint)Monitor.OutputIndex, &o), "EnumOutputs");
            output = o;

            // D3D_DRIVER_TYPE_UNKNOWN (0) con adattatore esplicito; D3D11_CREATE_DEVICE_BGRA_SUPPORT (0x20).
            Check(D3D11CreateDevice(adapter, 0, IntPtr.Zero, 0x20, IntPtr.Zero, 0, 7, out _device, out _, out _context), "D3D11CreateDevice");
            Check(QueryInterface(output, IID_IDXGIOutput1, out output1), "IDXGIOutput1");

            IntPtr dup;
            Check(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr*, int>)Fn(output1, 22))(output1, _device, &dup), "DuplicateOutput");
            _duplication = dup;

            var desc = GetOutputDesc(output);
            Width = desc.DesktopCoordinates.Width;
            Height = desc.DesktopCoordinates.Height;
            if (desc.Rotation is 2 or 4) (Width, Height) = (Height, Width); // l'immagine catturata non è ruotata

            var td = new D3D11_TEXTURE2D_DESC
            {
                Width = (uint)Width, Height = (uint)Height, MipLevels = 1, ArraySize = 1,
                Format = DXGI_FORMAT_B8G8R8A8_UNORM, SampleCount = 1, SampleQuality = 0,
                Usage = 3 /* STAGING */, BindFlags = 0, CPUAccessFlags = 0x20000 /* READ */, MiscFlags = 0,
            };
            IntPtr tex;
            Check(((delegate* unmanaged[Stdcall]<IntPtr, D3D11_TEXTURE2D_DESC*, IntPtr, IntPtr*, int>)Fn(_device, 5))(_device, &td, IntPtr.Zero, &tex), "CreateTexture2D");
            _staging = tex;
            Log.Info($"Cattura avviata su {Monitor.DeviceName} ({Width}x{Height})");
        }
        catch
        {
            Dispose();
            throw;
        }
        finally
        {
            Release(ref output1);
            Release(ref output);
            Release(ref adapter);
            Release(ref factory);
        }
    }

    private static void Check(int hr, string what)
    {
        if (hr < 0) throw new COMException($"{what} non riuscito (0x{hr:X8})", hr);
    }

    /// <summary>Attende un nuovo fotogramma (fino a timeoutMs) e lo copia nella texture leggibile dalla CPU.</summary>
    public CaptureResult Acquire(int timeoutMs)
    {
        if (_frameHeld)
        {
            ((delegate* unmanaged[Stdcall]<IntPtr, int>)Fn(_duplication, 14))(_duplication);
            _frameHeld = false;
        }

        DXGI_OUTDUPL_FRAME_INFO info;
        IntPtr resource;
        int hr = ((delegate* unmanaged[Stdcall]<IntPtr, uint, DXGI_OUTDUPL_FRAME_INFO*, IntPtr*, int>)Fn(_duplication, 8))(_duplication, (uint)timeoutMs, &info, &resource);
        if (hr == DXGI_ERROR_WAIT_TIMEOUT) return CaptureResult.Timeout;
        if (hr == DXGI_ERROR_ACCESS_LOST) return CaptureResult.AccessLost;
        if (hr < 0) { Log.Warn($"AcquireNextFrame 0x{hr:X8}"); return CaptureResult.Error; }
        _frameHeld = true;

        try
        {
            if (info.LastMouseUpdateTime != 0)
            {
                CursorX = info.PointerPosition.X;
                CursorY = info.PointerPosition.Y;
                CursorVisible = info.PointerVisible != 0;
            }
            // Solo movimento del mouse, nessun cambiamento dell'immagine.
            if (info.LastPresentTime == 0 && _stagingValid) return CaptureResult.Timeout;

            Check(QueryInterface(resource, IID_ID3D11Texture2D, out IntPtr texture), "QI ID3D11Texture2D");
            try
            {
                ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, void>)Fn(_context, 47))(_context, _staging, texture);
                _stagingValid = true;
            }
            finally { Release(ref texture); }
            return CaptureResult.NewFrame;
        }
        finally { Release(ref resource); }
    }

    /// <summary>True se esiste già un'immagine valida (utile per rimandarla come fotogramma chiave).</summary>
    public bool HasImage => _stagingValid;

    /// <summary>Accesso ai pixel BGRA dell'ultima immagine catturata.</summary>
    public void WithPixels(Action<IntPtr, int> use)
    {
        D3D11_MAPPED_SUBRESOURCE mapped;
        // D3D11_MAP_READ = 1
        int hr = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, int, uint, D3D11_MAPPED_SUBRESOURCE*, int>)Fn(_context, 14))(_context, _staging, 0, 1, 0, &mapped);
        Check(hr, "Map");
        try { use(mapped.pData, (int)mapped.RowPitch); }
        finally { ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, void>)Fn(_context, 15))(_context, _staging, 0); }
    }

    public void Dispose()
    {
        if (_frameHeld && _duplication != IntPtr.Zero)
        {
            try { ((delegate* unmanaged[Stdcall]<IntPtr, int>)Fn(_duplication, 14))(_duplication); } catch { }
            _frameHeld = false;
        }
        Release(ref _staging);
        Release(ref _duplication);
        Release(ref _context);
        Release(ref _device);
    }
}
