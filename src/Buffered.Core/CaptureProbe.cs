using System.Runtime.InteropServices;

namespace Buffered;

/// <summary>Diagnostics: watches how a window capture behaves while the window is shown, covered, minimized and restored.</summary>
public static class CaptureProbe
{
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hwnd);

    public static void Run(IntPtr hwnd, int seconds, Action<string> log)
    {
        using var gpu = new Gpu();
        using var cap = new ScreenCapture(gpu, IntPtr.Zero, hwnd);
        cap.SourceClosed += () => log("!! capture source closed");
        cap.Start();
        long last = 0;
        for (int s = 1; s <= seconds; s++)
        {
            Thread.Sleep(1000);
            long n = cap.FramesReceived;
            log($"t={s,2}s  frames in the last second={n - last,3}  capture size={cap.Width}x{cap.Height}  minimized={IsIconic(hwnd)}");
            last = n;
        }
    }

    /// <summary>Diagnostics: records the main monitor for a while and logs, each second, how black the capture is and how lit the screen itself is
    /// (the two readings the recorder uses to notice a capture stuck on black).</summary>
    public static void RunBlackCheck(int seconds, Action<string> log)
    {
        var mon = Monitors.Resolve(null);
        using var gpu = new Gpu();
        using var cap = new ScreenCapture(gpu, mon.Handle);
        cap.Start();
        if (!cap.FirstFrame.Wait(5000)) { log("no frames"); return; }
        for (int s = 1; s <= seconds; s++)
        {
            Thread.Sleep(1000);
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var dark = cap.DarkShare();
            long darkMs = sw.ElapsedMilliseconds; sw.Restart();
            var lit = Native.ScreenLitShare(mon.Handle, ScreenCapture.ProbeCols, ScreenCapture.ProbeRows);
            log($"t={s,2}s  {mon.DeviceName} {cap.Width}x{cap.Height}  capture dark={dark:P0} ({darkMs} ms)  screen lit={lit:P0} ({sw.ElapsedMilliseconds} ms)  frames={cap.FramesReceived}");
        }
    }
}
