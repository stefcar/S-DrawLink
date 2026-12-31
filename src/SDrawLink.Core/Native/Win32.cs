using System.Runtime.InteropServices;

namespace SDrawLink.Native;

// Dichiarazioni Win32 verificate contro gli header di Windows (layout a 64 bit).
// Dimensioni attese: POINTER_INFO 96, POINTER_PEN_INFO 120, POINTER_TOUCH_INFO 144,
// POINTER_TYPE_INFO 152, INPUT 40.

public enum PointerInputType : uint
{
    Pointer = 1,
    Touch = 2,
    Pen = 3,
    Mouse = 4,
    Touchpad = 5,
}

[Flags]
public enum PointerFlags : uint
{
    None = 0x00000000,
    New = 0x00000001,
    InRange = 0x00000002,
    InContact = 0x00000004,
    FirstButton = 0x00000010,
    SecondButton = 0x00000020,
    ThirdButton = 0x00000040,
    FourthButton = 0x00000080,
    FifthButton = 0x00000100,
    Primary = 0x00002000,
    Confidence = 0x00004000,
    Canceled = 0x00008000,
    Down = 0x00010000,
    Update = 0x00020000,
    Up = 0x00040000,
    Wheel = 0x00080000,
    HWheel = 0x00100000,
    CaptureChanged = 0x00200000,
    HasTransform = 0x00400000,
}

[Flags]
public enum PenFlags : uint
{
    None = 0,
    Barrel = 0x1,
    Inverted = 0x2,
    Eraser = 0x4,
}

[Flags]
public enum PenMask : uint
{
    None = 0,
    Pressure = 0x1,
    Rotation = 0x2,
    TiltX = 0x4,
    TiltY = 0x8,
}

[Flags]
public enum TouchMask : uint
{
    None = 0,
    ContactArea = 0x1,
    Orientation = 0x2,
    Pressure = 0x4,
}

[StructLayout(LayoutKind.Sequential)]
public struct POINT
{
    public int X;
    public int Y;
    public POINT(int x, int y) { X = x; Y = y; }
}

[StructLayout(LayoutKind.Sequential)]
public struct RECT
{
    public int Left, Top, Right, Bottom;
    public readonly int Width => Right - Left;
    public readonly int Height => Bottom - Top;
}

[StructLayout(LayoutKind.Sequential)]
public struct POINTER_INFO
{
    public PointerInputType pointerType;
    public uint pointerId;
    public uint frameId;
    public PointerFlags pointerFlags;
    public IntPtr sourceDevice;
    public IntPtr hwndTarget;
    public POINT ptPixelLocation;
    public POINT ptHimetricLocation;
    public POINT ptPixelLocationRaw;
    public POINT ptHimetricLocationRaw;
    public uint dwTime;
    public uint historyCount;
    public int InputData;
    public uint dwKeyStates;
    public ulong PerformanceCount;
    public int ButtonChangeType;
}

[StructLayout(LayoutKind.Sequential)]
public struct POINTER_PEN_INFO
{
    public POINTER_INFO pointerInfo;
    public PenFlags penFlags;
    public PenMask penMask;
    public uint pressure;
    public uint rotation;
    public int tiltX;
    public int tiltY;
}

[StructLayout(LayoutKind.Sequential)]
public struct POINTER_TOUCH_INFO
{
    public POINTER_INFO pointerInfo;
    public uint touchFlags;
    public TouchMask touchMask;
    public RECT rcContact;
    public RECT rcContactRaw;
    public uint orientation;
    public uint pressure;
}

/// <summary>POINTER_TYPE_INFO: tipo + union (touch|pen). L'unione è allineata a 8 byte su 64 bit.</summary>
[StructLayout(LayoutKind.Explicit, Size = 152)]
public struct POINTER_TYPE_INFO
{
    [FieldOffset(0)] public PointerInputType type;
    [FieldOffset(8)] public POINTER_TOUCH_INFO touchInfo;
    [FieldOffset(8)] public POINTER_PEN_INFO penInfo;
}

[StructLayout(LayoutKind.Sequential)]
public struct KEYBDINPUT
{
    public ushort wVk;
    public ushort wScan;
    public uint dwFlags;
    public uint time;
    public IntPtr dwExtraInfo;
}

[StructLayout(LayoutKind.Sequential)]
public struct MOUSEINPUT
{
    public int dx;
    public int dy;
    public uint mouseData;
    public uint dwFlags;
    public uint time;
    public IntPtr dwExtraInfo;
}

[StructLayout(LayoutKind.Explicit, Size = 40)]
public struct INPUT
{
    [FieldOffset(0)] public uint type;
    [FieldOffset(8)] public KEYBDINPUT ki;
    [FieldOffset(8)] public MOUSEINPUT mi;
}

public static unsafe class Win32
{
    public const int WM_POINTERUPDATE = 0x0245;
    public const int WM_POINTERDOWN = 0x0246;
    public const int WM_POINTERUP = 0x0247;
    public const int WM_POINTERENTER = 0x0249;
    public const int WM_POINTERLEAVE = 0x024A;
    public const int WM_POINTERCAPTURECHANGED = 0x024C;
    public const int WM_POINTERACTIVATE = 0x024B;
    public const int WM_POINTERWHEEL = 0x024E;
    public const int GWLP_WNDPROC = -4;
    public const int PA_NOACTIVATE = 3;

    public const uint INPUT_MOUSE = 0;
    public const uint INPUT_KEYBOARD = 1;
    public const uint MOUSEEVENTF_MOVE = 0x0001, MOUSEEVENTF_LEFTDOWN = 0x0002, MOUSEEVENTF_LEFTUP = 0x0004,
        MOUSEEVENTF_RIGHTDOWN = 0x0008, MOUSEEVENTF_RIGHTUP = 0x0010, MOUSEEVENTF_WHEEL = 0x0800, MOUSEEVENTF_HWHEEL = 0x01000,
        MOUSEEVENTF_VIRTUALDESK = 0x4000, MOUSEEVENTF_ABSOLUTE = 0x8000;
    public const uint KEYEVENTF_EXTENDEDKEY = 0x0001;
    public const uint KEYEVENTF_KEYUP = 0x0002;
    public const uint KEYEVENTF_SCANCODE = 0x0008;

    public const int POINTER_FEEDBACK_DEFAULT = 1;
    public const int POINTER_FEEDBACK_INDIRECT = 2;
    public const int POINTER_FEEDBACK_NONE = 3;

    public static uint GetPointerId(IntPtr wParam) => (uint)((ulong)wParam & 0xFFFF);

    // --- Iniezione (lato PC) ---
    [DllImport("user32.dll", SetLastError = true)]
    public static extern IntPtr CreateSyntheticPointerDevice(PointerInputType pointerType, uint maxCount, int mode);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool InjectSyntheticPointerInput(IntPtr device, [In] POINTER_TYPE_INFO[] pointerInfo, uint count);

    [DllImport("user32.dll")]
    public static extern void DestroySyntheticPointerDevice(IntPtr device);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern uint SendInput(uint nInputs, [In] INPUT[] pInputs, int cbSize);

    [DllImport("user32.dll")]
    public static extern uint MapVirtualKeyW(uint uCode, uint uMapType);

    // --- Lettura puntatore (lato Surface) ---
    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool GetPointerType(uint pointerId, out PointerInputType pointerType);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool GetPointerInfo(uint pointerId, out POINTER_INFO pointerInfo);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool GetPointerPenInfo(uint pointerId, out POINTER_PEN_INFO penInfo);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool GetPointerPenInfoHistory(uint pointerId, ref uint entriesCount, [Out] POINTER_PEN_INFO[] penInfo);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool GetPointerTouchInfo(uint pointerId, out POINTER_TOUCH_INFO touchInfo);

    [DllImport("user32.dll")]
    public static extern bool ScreenToClient(IntPtr hWnd, ref POINT lpPoint);

    [DllImport("user32.dll")]
    public static extern bool SetWindowFeedbackSetting(IntPtr hwnd, int feedback, uint dwFlags, uint size, IntPtr configuration);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern bool SetPropW(IntPtr hWnd, string lpString, IntPtr hData);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    public static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    [DllImport("user32.dll", EntryPoint = "CallWindowProcW")]
    public static extern IntPtr CallWindowProc(IntPtr lpPrevWndFunc, IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    public static extern int GetSystemMetrics(int nIndex);
    public const int SM_CXSCREEN = 0, SM_CYSCREEN = 1;

    [DllImport("winmm.dll")]
    public static extern uint timeBeginPeriod(uint uPeriod);

    [DllImport("winmm.dll")]
    public static extern uint timeEndPeriod(uint uPeriod);

    /// <summary>Disattiva i feedback visivi di Windows (cerchi, tieni premuto) su una finestra.</summary>
    public static void DisableInkFeedback(IntPtr hwnd)
    {
        // TABLET_DISABLE_PRESSANDHOLD | PENTAPFEEDBACK | PENBARRELFEEDBACK | FLICKS | SMOOTHSCROLLING | FLICKFALLBACKKEYS
        const int flags = 0x00000001 | 0x00000008 | 0x00000010 | 0x00010000 | 0x00080000 | 0x00100000;
        SetPropW(hwnd, "MicrosoftTabletPenServiceProperty", new IntPtr(flags));
        int off = 0;
        // FEEDBACK_TOUCH_CONTACTVISUALIZATION (1) ... FEEDBACK_GESTURE_PRESSANDTAP (11)
        for (int f = 1; f <= 11; f++)
            SetWindowFeedbackSetting(hwnd, f, 0, sizeof(int), (IntPtr)(&off));
    }
}
