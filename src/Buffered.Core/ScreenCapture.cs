using System.Runtime.InteropServices;
using Vortice.Direct3D11;
using Vortice.Mathematics;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;
using WinRT;

namespace Buffered;

/// <summary>
/// Captures a monitor, or one window, with Windows Graphics Capture (a window without its title bar and borders). Every arriving frame is copied into a
/// persistent "latest" texture, so the encoder can sample it at a fixed rate independent of the display rate.
/// </summary>
internal sealed class ScreenCapture : IDisposable
{
    private readonly Gpu _gpu;
    private Direct3D11CaptureFramePool? _pool;
    private GraphicsCaptureSession? _session;
    private GraphicsCaptureItem? _item;
    private ID3D11Texture2D? _latest;
    private long _frames;

    public int Width { get; private set; }
    public int Height { get; private set; }
    public ID3D11Texture2D? Latest => _latest;
    public long FramesReceived => Interlocked.Read(ref _frames);
    public readonly ManualResetEventSlim FirstFrame = new(false);

    private readonly IntPtr _monitor;
    private IDirect3DDevice? _winrtDevice;

    private readonly IntPtr _window;

    /// <summary>Captures a monitor, or, when a window handle is given, just that window.</summary>
    public ScreenCapture(Gpu gpu, IntPtr monitor, IntPtr window = default, int targetFps = 0) { _gpu = gpu; _monitor = monitor; _window = window; _targetFps = targetFps; }

    private readonly int _targetFps;
    private int _itemW, _itemH;
    /// <summary>The part of each captured frame that is kept (a windowed game's picture without its title bar), or null for all of it.</summary>
    private (int X, int Y, int W, int H)? _crop;

    /// <summary>Raised when the captured window or display goes away (for example the game is closed).</summary>
    public event Action? SourceClosed;
    /// <summary>Raised once if the captured content changes size (for example the game window was resized).</summary>
    public event Action? SizeChanged;
    private bool _sizeReported;

    public void Start()
    {
        var monitor = _monitor;

        // GraphicsCaptureItem for the monitor, via the interop factory.
        var factoryPtr = Native.GetFactory("Windows.Graphics.Capture.GraphicsCaptureItem", Native.IID_IGraphicsCaptureItemInterop);
        var interop = (IGraphicsCaptureItemInterop)Marshal.GetObjectForIUnknown(factoryPtr);
        var iid = Native.IID_IGraphicsCaptureItem;
        var itemPtr = _window != IntPtr.Zero ? interop.CreateForWindow(_window, ref iid) : interop.CreateForMonitor(monitor, ref iid);
        _item = MarshalInspectable<GraphicsCaptureItem>.FromAbi(itemPtr);
        _item.Closed += (_, _) => SourceClosed?.Invoke();
        // FromAbi takes its own reference; give back the ones we were handed so nothing is left holding the device.
        Marshal.Release(itemPtr);
        Marshal.ReleaseComObject(interop);
        Marshal.Release(factoryPtr);

        // WinRT Direct3D device wrapping our D3D11 device.
        Marshal.ThrowExceptionForHR(Native.CreateDirect3D11DeviceFromDXGIDevice(_gpu.DxgiDevice.NativePointer, out var devPtr));
        var winrtDevice = MarshalInterface<IDirect3DDevice>.FromAbi(devPtr);
        Marshal.Release(devPtr);
        _winrtDevice = winrtDevice;

        _itemW = Width = _item.Size.Width;
        _itemH = Height = _item.Size.Height;
        // A game in a window: record only its own picture, without the title bar and borders around it.
        if (_window != IntPtr.Zero && Native.ClientCrop(_window, _itemW, _itemH) is { } c)
        {
            _crop = c;
            Width = c.W; Height = c.H;
        }

        _pool = Direct3D11CaptureFramePool.CreateFreeThreaded(
            winrtDevice, DirectXPixelFormat.B8G8R8A8UIntNormalized, 2, _item.Size);
        _pool.FrameArrived += OnFrame;
        _session = _pool.CreateCaptureSession(_item);
        try { _session.IsCursorCaptureEnabled = true; } catch { }
        try { _session.IsBorderRequired = false; } catch { }
        // The encoder samples the newest frame at a fixed rate, so frames arriving faster than that are copied for nothing
        // (a 144 Hz display against 60 fps recording wastes more than half of them). Capture at 1.5x the recording rate:
        // always a fresh frame to pick from, without sampling and delivery rates lining up exactly.
        double captureFps = _targetFps > 0 ? _targetFps * 1.5 : 144;
        try { _session.MinUpdateInterval = TimeSpan.FromMilliseconds(1000.0 / captureFps); } catch { }
        _session.StartCapture();
    }

    private void OnFrame(Direct3D11CaptureFramePool sender, object args)
    {
        using var frame = sender.TryGetNextFrame();
        if (frame is null) return;

        var content = frame.ContentSize;
        if (!_sizeReported && (content.Width != _itemW || content.Height != _itemH))
        {
            _sizeReported = true;
            SizeChanged?.Invoke();
        }

        using var surface = frame.Surface; // closing it releases this frame's GPU surface right away
        var access = (IDirect3DDxgiInterfaceAccess)Marshal.GetObjectForIUnknown(
            ((IWinRTObject)surface).NativeObject.ThisPtr);
        var texIid = Native.IID_ID3D11Texture2D;
        var texPtr = access.GetInterface(ref texIid);
        Marshal.ReleaseComObject(access); // one wrapper per frame otherwise, each holding the surface until a GC
        using var tex = new ID3D11Texture2D(texPtr);

        lock (_gpu.Lock)
        {
            if (_latest is null)
            {
                var d = tex.Description;
                d.Width = (uint)Width; d.Height = (uint)Height;
                d.BindFlags = BindFlags.ShaderResource | BindFlags.RenderTarget;
                d.MiscFlags = ResourceOptionFlags.None;
                d.CPUAccessFlags = CpuAccessFlags.None;
                d.Usage = ResourceUsage.Default;
                _latest = _gpu.Device.CreateTexture2D(d);
            }
            if (_crop is { } c)
            {
                var td = tex.Description;   // the pool's surfaces can be larger than the window, never smaller than what was captured
                if (c.X + c.W <= td.Width && c.Y + c.H <= td.Height)
                    _gpu.Context.CopySubresourceRegion(_latest, 0, 0, 0, 0, tex, 0, new Box(c.X, c.Y, 0, c.X + c.W, c.Y + c.H, 1));
            }
            else _gpu.Context.CopyResource(_latest, tex);
        }
        Interlocked.Increment(ref _frames);
        FirstFrame.Set();
    }

    public const int ProbeCols = 16, ProbeRows = 9;
    private ID3D11Texture2D? _probe;

    /// <summary>
    /// What share of a grid of points in the newest captured frame is (near) black, or null before the first frame.
    /// After the screen wakes up, Windows Graphics Capture can keep delivering frames that are black except for the cursor; this lets that be noticed.
    /// </summary>
    public double? DarkShare()
    {
        lock (_gpu.Lock)
        {
            if (_latest is null) return null;
            _probe ??= _gpu.Device.CreateTexture2D(new Texture2DDescription
            {
                Width = ProbeCols, Height = ProbeRows, MipLevels = 1, ArraySize = 1,
                Format = _latest.Description.Format, SampleDescription = new Vortice.DXGI.SampleDescription(1, 0),
                Usage = ResourceUsage.Staging, CPUAccessFlags = CpuAccessFlags.Read,
            });
            for (int r = 0; r < ProbeRows; r++)
                for (int c = 0; c < ProbeCols; c++)
                {
                    int x = (int)((c + 0.5) * Width / ProbeCols), y = (int)((r + 0.5) * Height / ProbeRows);
                    _gpu.Context.CopySubresourceRegion(_probe, 0, (uint)c, (uint)r, 0, _latest, 0, new Box(x, y, 0, x + 1, y + 1, 1));
                }
            var map = _gpu.Context.Map(_probe, 0, MapMode.Read, Vortice.Direct3D11.MapFlags.None);
            try
            {
                int dark = 0;
                for (int r = 0; r < ProbeRows; r++)
                {
                    IntPtr row = map.DataPointer + (nint)(r * map.RowPitch);
                    for (int c = 0; c < ProbeCols; c++)
                    {
                        int b = Marshal.ReadByte(row, c * 4), g = Marshal.ReadByte(row, c * 4 + 1), red = Marshal.ReadByte(row, c * 4 + 2);
                        if (b + g + red < 24) dark++;
                    }
                }
                return dark / (double)(ProbeCols * ProbeRows);
            }
            finally { _gpu.Context.Unmap(_probe, 0); }
        }
    }

    public void Dispose()
    {
        _session?.Dispose();
        if (_pool is not null) { _pool.FrameArrived -= OnFrame; _pool.Dispose(); }
        lock (_gpu.Lock) { _probe?.Dispose(); _probe = null; }
        _latest?.Dispose();
        // This wrapper holds its own reference to the D3D11 device; close it or the device never goes away.
        try { _winrtDevice?.Dispose(); } catch { }
        _winrtDevice = null; _item = null; _pool = null; _session = null;
    }
}
