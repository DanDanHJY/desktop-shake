using System;
using System.ComponentModel;
using System.Drawing;
using System.Runtime.InteropServices;

internal sealed class ScreenFrame : IDisposable
{
    private const uint SrcCopy = 0x00cc0020;
    private const uint CaptureBlt = 0x40000000;
    private readonly int padding;
    private IntPtr memoryDc;
    private IntPtr bitmap;
    private IntPtr previousBitmap;

    internal Rectangle Bounds { get; private set; }

    private ScreenFrame(Rectangle bounds, int padding)
    {
        Bounds = bounds;
        this.padding = padding;
    }

    internal static ScreenFrame Capture(Rectangle bounds, int padding)
    {
        IntPtr desktopDc = GetDC(IntPtr.Zero);
        if (desktopDc == IntPtr.Zero)
            throw LastError("无法读取桌面画面");

        var frame = new ScreenFrame(bounds, padding);
        bool ready = false;
        try
        {
            frame.CaptureFrom(desktopDc);
            ready = true;
            return frame;
        }
        finally
        {
            ReleaseDC(IntPtr.Zero, desktopDc);
            if (!ready)
                frame.Dispose();
        }
    }

    private void CaptureFrom(IntPtr desktopDc)
    {
        int width = Bounds.Width;
        int height = Bounds.Height;
        int paddedWidth = width + 2 * padding;

        memoryDc = CreateCompatibleDC(desktopDc);
        if (memoryDc == IntPtr.Zero)
            throw LastError("无法创建画面缓冲区");

        bitmap = CreateCompatibleBitmap(desktopDc, paddedWidth, height + 2 * padding);
        if (bitmap == IntPtr.Zero)
            throw LastError("无法分配画面缓冲区");

        IntPtr previous = SelectObject(memoryDc, bitmap);
        if (previous == IntPtr.Zero || previous == new IntPtr(-1))
            throw LastError("无法准备画面缓冲区");
        previousBitmap = previous;

        if (!BitBlt(memoryDc, padding, padding, width, height,
            desktopDc, Bounds.Left, Bounds.Top, SrcCopy | CaptureBlt))
            throw LastError("无法捕获显示器画面");

        // Extend the outermost pixels so moving the snapshot never reveals a blank edge.
        if (!StretchBlt(memoryDc, 0, padding, padding, height,
                memoryDc, padding, padding, 1, height, SrcCopy) ||
            !StretchBlt(memoryDc, padding + width, padding, padding, height,
                memoryDc, padding + width - 1, padding, 1, height, SrcCopy) ||
            !StretchBlt(memoryDc, 0, 0, paddedWidth, padding,
                memoryDc, 0, padding, paddedWidth, 1, SrcCopy) ||
            !StretchBlt(memoryDc, 0, padding + height, paddedWidth, padding,
                memoryDc, 0, padding + height - 1, paddedWidth, 1, SrcCopy))
            throw LastError("无法填充显示器画面的边缘");
    }

    internal void Draw(Graphics graphics, Point offset)
    {
        IntPtr paintDc = graphics.GetHdc();
        try
        {
            if (!BitBlt(paintDc, 0, 0, Bounds.Width, Bounds.Height,
                memoryDc, padding - offset.X, padding - offset.Y, SrcCopy))
                throw LastError("无法绘制震动画面");
        }
        finally
        {
            graphics.ReleaseHdc(paintDc);
        }
    }

    public void Dispose()
    {
        if (previousBitmap != IntPtr.Zero)
        {
            SelectObject(memoryDc, previousBitmap);
            previousBitmap = IntPtr.Zero;
        }
        if (bitmap != IntPtr.Zero)
        {
            DeleteObject(bitmap);
            bitmap = IntPtr.Zero;
        }
        if (memoryDc != IntPtr.Zero)
        {
            DeleteDC(memoryDc);
            memoryDc = IntPtr.Zero;
        }
    }

    private static Win32Exception LastError(string operation)
    {
        int code = Marshal.GetLastWin32Error();
        string details = code == 0 ? "" : "：" + new Win32Exception(code).Message;
        return new Win32Exception(code, operation + details);
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr GetDC(IntPtr window);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr window, IntPtr dc);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern IntPtr CreateCompatibleDC(IntPtr dc);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern IntPtr CreateCompatibleBitmap(IntPtr dc, int width, int height);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern IntPtr SelectObject(IntPtr dc, IntPtr value);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern bool BitBlt(IntPtr target, int x, int y, int width, int height,
        IntPtr source, int sourceX, int sourceY, uint operation);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern bool StretchBlt(IntPtr target, int x, int y, int width, int height,
        IntPtr source, int sourceX, int sourceY, int sourceWidth, int sourceHeight, uint operation);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr value);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteDC(IntPtr dc);
}
