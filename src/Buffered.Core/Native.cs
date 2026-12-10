using System.Runtime.InteropServices;

namespace Buffered;

internal static class Native
{
    [DllImport("user32.dll")] public static extern short GetAsyncKeyState(int vKey);
    [DllImport("user32.dll")] public static extern IntPtr MonitorFromPoint(POINT pt, uint flags);
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);

    [DllImport("combase.dll")] public static extern int RoGetActivationFactory(IntPtr activatableClassId, ref Guid iid, out IntPtr factory);
    [DllImport("combase.dll", CharSet = CharSet.Unicode)] public static extern int WindowsCreateString(string src, int length, out IntPtr hstring);
    [DllImport("combase.dll")] public static extern int WindowsDeleteString(IntPtr hstring);

    [DllImport("d3d11.dll")] public static extern int CreateDirect3D11DeviceFromDXGIDevice(IntPtr dxgiDevice, out IntPtr graphicsDevice);

    public delegate bool MonitorEnumProc(IntPtr monitor, IntPtr hdc, ref RECT rect, IntPtr data);
    [DllImport("user32.dll")] public static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr clip, MonitorEnumProc proc, IntPtr data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern bool GetMonitorInfo(IntPtr monitor, ref MONITORINFOEX info);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern bool EnumDisplaySettings(string deviceName, int modeNum, ref DEVMODE mode);
    public const int ENUM_CURRENT_SETTINGS = -1;
    public const uint MONITORINFOF_PRIMARY = 1;

    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct MONITORINFOEX
    {
        public int cbSize;
        public RECT rcMonitor, rcWork;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string szDevice;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct DEVMODE
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmDeviceName;
        public ushort dmSpecVersion, dmDriverVersion, dmSize, dmDriverExtra;
        public uint dmFields;
        public int dmPositionX, dmPositionY;
        public uint dmDisplayOrientation, dmDisplayFixedOutput;
        public short dmColor, dmDuplex, dmYResolution, dmTTOption, dmCollate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmFormName;
        public ushort dmLogPixels;
        public uint dmBitsPerPel, dmPelsWidth, dmPelsHeight, dmDisplayFlags, dmDisplayFrequency;
        public uint dmICMMethod, dmICMIntent, dmMediaType, dmDitherType, dmReserved1, dmReserved2, dmPanningWidth, dmPanningHeight;
    }

    [StructLayout(LayoutKind.Sequential)] public struct POINT { public int X, Y; }
    public const uint MONITOR_DEFAULTTOPRIMARY = 1;

    [DllImport("user32.dll")] public static extern bool GetClientRect(IntPtr hwnd, out RECT rect);
    [DllImport("user32.dll")] public static extern bool ClientToScreen(IntPtr hwnd, ref POINT point);
    [DllImport("dwmapi.dll")] public static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out RECT value, int size);
    public const int DWMWA_EXTENDED_FRAME_BOUNDS = 9;

    /// <summary>
    /// Where a window's own picture (its client area: no title bar, no borders) sits inside what Windows Graphics Capture delivers for
    /// that window, in pixels. Capture delivers the visible frame (DWM's extended frame bounds), so the client area is found relative to that.
    /// Null if the window has no frame around its picture (borderless and full-screen games) or the numbers don't add up.
    /// </summary>
    public static (int X, int Y, int W, int H)? ClientCrop(IntPtr hwnd, int capturedW, int capturedH)
    {
        if (!GetClientRect(hwnd, out var client)) return null;
        int w = client.Right - client.Left, h = client.Bottom - client.Top;
        if (w <= 0 || h <= 0) return null;
        var origin = new POINT();
        if (!ClientToScreen(hwnd, ref origin)) return null;

        int x, y;
        if (DwmGetWindowAttribute(hwnd, DWMWA_EXTENDED_FRAME_BOUNDS, out var frame, Marshal.SizeOf<RECT>()) == 0
            && frame.Right - frame.Left == capturedW && frame.Bottom - frame.Top == capturedH)
        {
            x = origin.X - frame.Left; y = origin.Y - frame.Top;
        }
        else
        {
            // The captured size doesn't match the frame (it shouldn't happen): assume equal borders left, right and bottom, and the title bar on top.
            x = (capturedW - w) / 2; y = capturedH - h - x;
        }
        if (x < 0 || y < 0 || x + w > capturedW || y + h > capturedH) return null;
        if (x == 0 && y == 0 && w == capturedW && h == capturedH) return null;   // nothing to cut away
        return (x, y, w, h);
    }

    [DllImport("user32.dll")] public static extern IntPtr GetDC(IntPtr hwnd);
    [DllImport("user32.dll")] public static extern int ReleaseDC(IntPtr hwnd, IntPtr hdc);
    [DllImport("gdi32.dll")] public static extern IntPtr CreateCompatibleDC(IntPtr hdc);
    [DllImport("gdi32.dll")] public static extern IntPtr CreateCompatibleBitmap(IntPtr hdc, int w, int h);
    [DllImport("gdi32.dll")] public static extern IntPtr SelectObject(IntPtr hdc, IntPtr obj);
    [DllImport("gdi32.dll")] public static extern bool DeleteObject(IntPtr obj);
    [DllImport("gdi32.dll")] public static extern bool DeleteDC(IntPtr hdc);
    [DllImport("gdi32.dll")] public static extern int SetStretchBltMode(IntPtr hdc, int mode);
    [DllImport("gdi32.dll")] public static extern bool StretchBlt(IntPtr dst, int dx, int dy, int dw, int dh, IntPtr src, int sx, int sy, int sw, int sh, uint rop);
    [DllImport("gdi32.dll")] public static extern uint GetPixel(IntPtr hdc, int x, int y);
    private const int COLORONCOLOR = 3;
    private const uint SRCCOPY = 0x00CC0020;

    /// <summary>
    /// What share of a cols x rows grid of points on the monitor shows something other than (near) black, as Windows draws the screen
    /// (the old GDI way, which does not depend on Windows Graphics Capture). Null if the screen can't be read (for example while it is locked).
    /// </summary>
    public static double? ScreenLitShare(IntPtr monitor, int cols, int rows)
    {
        var mi = new MONITORINFOEX { cbSize = Marshal.SizeOf<MONITORINFOEX>() };
        if (!GetMonitorInfo(monitor, ref mi)) return null;
        var r = mi.rcMonitor;
        int w = r.Right - r.Left, h = r.Bottom - r.Top;
        if (w <= 0 || h <= 0) return null;

        IntPtr screen = GetDC(IntPtr.Zero);
        if (screen == IntPtr.Zero) return null;
        IntPtr mem = CreateCompatibleDC(screen), bmp = CreateCompatibleBitmap(screen, cols, rows), old = IntPtr.Zero;
        try
        {
            if (mem == IntPtr.Zero || bmp == IntPtr.Zero) return null;
            old = SelectObject(mem, bmp);
            SetStretchBltMode(mem, COLORONCOLOR);   // picks single pixels (one per grid point) instead of averaging the whole screen
            if (!StretchBlt(mem, 0, 0, cols, rows, screen, r.Left, r.Top, w, h, SRCCOPY)) return null;
            int lit = 0;
            for (int y = 0; y < rows; y++)
                for (int x = 0; x < cols; x++)
                {
                    uint p = GetPixel(mem, x, y);
                    if (p == 0xFFFFFFFF) return null;
                    if ((p & 0xFF) + ((p >> 8) & 0xFF) + ((p >> 16) & 0xFF) >= 48) lit++;
                }
            return lit / (double)(cols * rows);
        }
        finally
        {
            if (old != IntPtr.Zero) SelectObject(mem, old);
            if (bmp != IntPtr.Zero) DeleteObject(bmp);
            if (mem != IntPtr.Zero) DeleteDC(mem);
            ReleaseDC(IntPtr.Zero, screen);
        }
    }

    public static readonly Guid IID_IGraphicsCaptureItem = new("79C3F95B-31F7-4EC2-A464-632EF5D30760");
    public static readonly Guid IID_ID3D11Texture2D = new("6f15aaf2-d208-4e89-9ab4-489535d34f9c");
    public static readonly Guid IID_IGraphicsCaptureItemInterop = new("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356");

    /// <summary>Gets the WinRT activation factory for a runtime class as a raw IUnknown pointer.</summary>
    public static IntPtr GetFactory(string runtimeClass, Guid iid)
    {
        Marshal.ThrowExceptionForHR(WindowsCreateString(runtimeClass, runtimeClass.Length, out var hs));
        try
        {
            Marshal.ThrowExceptionForHR(RoGetActivationFactory(hs, ref iid, out var f));
            return f;
        }
        finally { WindowsDeleteString(hs); }
    }
}

[ComImport, Guid("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IGraphicsCaptureItemInterop
{
    IntPtr CreateForWindow(IntPtr window, [In] ref Guid iid);
    IntPtr CreateForMonitor(IntPtr monitor, [In] ref Guid iid);
}

[ComImport, Guid("A9B3D012-3DF2-4EE3-B8D1-8695F457D3C1"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IDirect3DDxgiInterfaceAccess
{
    IntPtr GetInterface([In] ref Guid iid);
}
