using System;
using System.Drawing;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Threading;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Inow;

// Preserve only the old app surface while WPF prepares the new layout.
// If composition is unavailable this same surface prevents a resize flash.
internal sealed class ZoomFrame : IDisposable
{
    const int DWMWA_TRANSITIONS_FORCEDISABLED = 3, DWMWA_CLOAK = 13;
    const uint WS_EX_NOACTIVATE = 0x08000000, WS_EX_LAYERED = 0x80000, WS_EX_TOOLWINDOW = 0x80,
        WS_EX_TRANSPARENT = 0x20, WS_EX_TOPMOST = 8, WS_POPUP = 0x80000000, WS_DISABLED = 0x08000000;
    const uint SWP_SHOWWINDOW = 0x40, SWP_NOACTIVATE = 0x10, SWP_NOMOVE = 2, SWP_NOSIZE = 1;
    const uint PW_RENDERFULLCONTENT = 2, ULW_ALPHA = 2;
    [StructLayout(LayoutKind.Sequential)]
    struct BlendFunction
    {
        public byte BlendOp, BlendFlags, SourceConstantAlpha, AlphaFormat;
    }
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int key, ref int value, int size);
    [DllImport("dwmapi.dll")] static extern int DwmFlush();
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);
    [StructLayout(LayoutKind.Sequential)] struct RECT { public int left, top, right, bottom; }
    [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr hwnd);
    [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr hwnd, IntPtr dc);
    [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [StructLayout(LayoutKind.Sequential)]
    struct BitmapInfo
    {
        public int HeaderSize, Width, Height;
        public ushort Planes, BitCount;
        public int Compression, ImageSize, XPels, YPels, ClrUsed, ClrImportant;
    }
    [DllImport("gdi32.dll")] static extern IntPtr CreateDIBSection(IntPtr dc, ref BitmapInfo info, uint usage, out IntPtr bits, IntPtr section, uint offset);
    [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr obj);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);
    [DllImport("user32.dll")] static extern bool PrintWindow(IntPtr hwnd, IntPtr dc, uint flags);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] static extern IntPtr CreateWindowEx(uint flags, string cls, string name, uint style, int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);
    [DllImport("user32.dll")] static extern bool DestroyWindow(IntPtr hwnd);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int w, int h, uint flags);
    [DllImport("user32.dll")] static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr dest, ref Point position, ref Size size, IntPtr src, ref Point origin, uint key, ref BlendFunction blend, uint flags);

    [DllImport("user32.dll",EntryPoint="GetWindowLongW")] static extern int GetStyle(IntPtr hwnd,int index);

    readonly IntPtr hwnd;
    readonly bool restoring;
    IntPtr frame, host;
    ZoomComposition? composition;
    readonly Stopwatch elapsed = new();
    bool disposed;

    ZoomFrame(IntPtr hwnd, bool restoring)
    {
        this.hwnd = hwnd;
        this.restoring = restoring;
    }

    static bool SetDwmFlag(IntPtr window, int key, int value) =>
        DwmSetWindowAttribute(window, key, ref value, sizeof(int)) == 0;

    public static ZoomFrame? Begin(IntPtr hwnd, bool restoring, bool visible, double cornerPixels, Rectangle destination)
    {
        if (!SetDwmFlag(hwnd, DWMWA_TRANSITIONS_FORCEDISABLED, 1)) return null;
        var zoom = new ZoomFrame(hwnd, restoring);
        if (visible) {
            zoom.frame = zoom.HoldFrame(cornerPixels);
            if (zoom.frame != IntPtr.Zero && !destination.IsEmpty)
                zoom.StartMotion(destination, cornerPixels);
        }
        return zoom;
    }

    // PrintWindow preserves premultiplied RGB but flattens alpha to 255.
    // Render just the corners with the same WPF clip and restore their alpha.
    static void RestoreCorners(IntPtr pixels, Size size, double radius)
    {
        var profile = CornerProfile.For(new System.Windows.Size(size.Width, size.Height), radius);
        int side = (int)Math.Ceiling(Math.Max(profile.X, profile.Y)) + 1;
        if (side <= 0 || side * 2 > Math.Min(size.Width, size.Height)) return;
        int span = side * 2;
        var visual = new DrawingVisual();
        var rect = new System.Windows.Rect(0, 0, span, span);
        using (var dc = visual.RenderOpen()) {
            dc.PushClip(CornerProfile.Shape(rect, radius));
            dc.DrawRectangle(System.Windows.Media.Brushes.White, null, rect);
            dc.Pop();
        }
        var mask = new RenderTargetBitmap(span, span, 96, 96, PixelFormats.Pbgra32);
        mask.Render(visual);
        var data = new byte[span * span * 4];
        mask.CopyPixels(data, span * 4, 0);
        for (int y = 0; y < span; y++) {
            int row = (y < side ? y : size.Height - span + y) * size.Width;
            for (int x = 0; x < span; x++) {
                int col = x < side ? x : size.Width - span + x;
                Marshal.WriteByte(pixels, (row + col) * 4 + 3, data[(y * span + x) * 4 + 3]);
            }
        }
    }

    IntPtr HoldFrame(double cornerPixels)
    {
        if (!GetWindowRect(hwnd, out var r)) return IntPtr.Zero;
        var pos = new Point(r.left, r.top);
        var size = new Size(r.right - r.left, r.bottom - r.top);
        var origin = new Point();
        var dc = GetDC(hwnd);
        if (dc == IntPtr.Zero) return IntPtr.Zero;
        var mem = CreateCompatibleDC(dc);
        var info = new BitmapInfo { HeaderSize = Marshal.SizeOf<BitmapInfo>(), Width = size.Width,
            Height = -size.Height, Planes = 1, BitCount = 32 };
        var bitmap = CreateDIBSection(dc, ref info, 0, out var pixels, IntPtr.Zero, 0);
        var old = SelectObject(mem, bitmap);
        IntPtr cover = IntPtr.Zero;
        bool active = false;
        try {
            if (pixels == IntPtr.Zero || old == IntPtr.Zero || !PrintWindow(hwnd, mem, PW_RENDERFULLCONTENT)) return IntPtr.Zero;

            if (!restoring) RestoreCorners(pixels, size, cornerPixels);

            // Owned windows would disappear when we cloak the main window.
            uint style = WS_EX_NOACTIVATE | WS_EX_LAYERED | WS_EX_TOOLWINDOW | WS_EX_TRANSPARENT
                | ((uint)GetStyle(hwnd, -20) & WS_EX_TOPMOST);
            cover = CreateWindowEx(style, "STATIC", "", WS_POPUP | WS_DISABLED,
                pos.X, pos.Y, size.Width, size.Height, IntPtr.Zero,
                IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
            var blend = new BlendFunction { SourceConstantAlpha = 255, AlphaFormat = 1 };
            if (cover == IntPtr.Zero || !UpdateLayeredWindow(cover, IntPtr.Zero, ref pos, ref size,
                mem, ref origin, 0, ref blend, ULW_ALPHA)) return IntPtr.Zero;

            if (!SetWindowPos(cover, IntPtr.Zero, 0, 0, 0, 0, SWP_SHOWWINDOW | SWP_NOACTIVATE | SWP_NOMOVE | SWP_NOSIZE))
                return IntPtr.Zero;
            DwmFlush();
            active = SetDwmFlag(hwnd, DWMWA_CLOAK, 1);
            return active ? cover : IntPtr.Zero;
        } finally {
            if (!active && cover != IntPtr.Zero) DestroyWindow(cover);
            SelectObject(mem, old);
            DeleteObject(bitmap);
            DeleteDC(mem);
            ReleaseDC(hwnd, dc);
        }
    }

    void StartMotion(Rectangle destination, double radius)
    {
        if (!GetWindowRect(frame, out var r) || destination.Width <= 0 || destination.Height <= 0) return;
        var source = Rectangle.FromLTRB(r.left, r.top, r.right, r.bottom);
        var union = Rectangle.Union(source, destination);
        source.Offset(-union.X, -union.Y);
        destination.Offset(-union.X, -union.Y);
        const uint WS_EX_NOREDIRECTIONBITMAP = 0x00200000;
        var style = WS_EX_NOREDIRECTIONBITMAP | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW | WS_EX_TRANSPARENT
            | ((uint)GetStyle(hwnd, -20) & WS_EX_TOPMOST);
        host = CreateWindowEx(style, "STATIC", "", WS_POPUP | WS_DISABLED, union.X, union.Y, union.Width, union.Height,
            IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
        if (host == IntPtr.Zero) return;
        try {
            composition = new ZoomComposition(host);
            composition.Play(frame, hwnd, source, destination, (float)radius, restoring);
            if (!SetWindowPos(host, IntPtr.Zero, 0, 0, 0, 0, SWP_SHOWWINDOW | SWP_NOACTIVATE | SWP_NOMOVE | SWP_NOSIZE))
                return;
            if (!SetDwmFlag(frame, DWMWA_CLOAK, 1)) {
                DestroyWindow(host);
                host = IntPtr.Zero;
                return;
            }
            elapsed.Start();
        } catch (Exception e) when (e is SharpGen.Runtime.SharpGenException or COMException
            or DllNotFoundException or EntryPointNotFoundException) {
            Debug.WriteLine(e);
        }
    }

    public async Task WaitForPaint()
    {
        await Dispatcher.Yield(DispatcherPriority.ContextIdle);
        if (frame == IntPtr.Zero || disposed) return;
        int remaining = elapsed.IsRunning ? (int)Math.Ceiling(ZoomComposition.Duration * 1000 - elapsed.Elapsed.TotalMilliseconds) : 0;
        await Task.Delay(Math.Max(32, remaining));
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        if (frame != IntPtr.Zero) {
            DwmFlush();
            SetDwmFlag(hwnd, DWMWA_CLOAK, 0);
            if (host != IntPtr.Zero) DestroyWindow(host);
            composition?.Dispose();
            DestroyWindow(frame);
        }
        SetDwmFlag(hwnd, DWMWA_TRANSITIONS_FORCEDISABLED, 0);
    }
}
