using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

[assembly: System.Reflection.AssemblyFileVersion(OnlineUpdate.CurrentVersion)]
[assembly: System.Reflection.AssemblyTitle(OnlineUpdate.ProductName)]

internal static class DesktopShake
{
    [STAThread]
    private static void Main(string[] args)
    {
        bool background = Array.IndexOf(args, "--background") >= 0;
        bool firstInstance;
        using (var showPanel = new EventWaitHandle(false, EventResetMode.AutoReset, OnlineUpdate.AppMutex + ".Show"))
        using (var instance = new Mutex(true, OnlineUpdate.AppMutex, out firstInstance))
        {
            if (!firstInstance)
            {
                if (!background)
                    showPanel.Set();
                return;
            }

            try
            {
                Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                using (var panel = new ShakePanel(showPanel))
                {
                    EventHandler start = null;
                    start = delegate
                    {
                        Application.Idle -= start;
                        panel.Start(background);
                    };
                    Application.Idle += start;
                    Application.Run();
                }
            }
            catch (Win32Exception error)
            {
                ShowError(error);
            }
            catch (InvalidOperationException error)
            {
                ShowError(error);
            }
            finally
            {
                instance.ReleaseMutex();
            }
        }
    }

    private static void ShowError(Exception error)
    {
        Environment.ExitCode = 1;
        MessageBox.Show("桌面震动工具遇到错误。\n\n" + error.Message, OnlineUpdate.ProductName,
            MessageBoxButtons.OK, MessageBoxIcon.Error);
    }
}

internal sealed class ShakeEffect : IDisposable
{
    internal const int DurationMs = 500;
    internal const int Padding = 10;

    private readonly List<ScreenFrame> frames = new List<ScreenFrame>();
    private readonly List<ShakeOverlay> overlays = new List<ShakeOverlay>();
    private readonly Stopwatch clock = new Stopwatch();
    private readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer { Interval = 15 };

    internal ShakeEffect()
    {
        timer.Tick += Animate;
    }

    internal void Start()
    {
        if (clock.IsRunning)
        {
            clock.Restart();
            foreach (ShakeOverlay overlay in overlays)
                overlay.SetOffset(Point.Empty);
            return;
        }

        if (!SystemInformation.UserInteractive)
            throw new InvalidOperationException("当前没有可用的交互式桌面。");

        Screen[] screens = Screen.AllScreens;
        if (screens.Length == 0)
            throw new InvalidOperationException("未找到可用的显示器。");

        try
        {
            foreach (Screen screen in screens)
                frames.Add(ScreenFrame.Capture(screen.Bounds, Padding));

            foreach (ScreenFrame frame in frames)
            {
                var overlay = new ShakeOverlay(frame, Stop);
                overlays.Add(overlay);
                overlay.Show();
            }

            clock.Start();
            timer.Start();
        }
        finally
        {
            if (!timer.Enabled)
                Stop();
        }
    }

    internal static Point OffsetAt(double elapsedMs)
    {
        double progress = elapsedMs / DurationMs;
        if (progress <= 0 || progress >= 1)
            return Point.Empty;

        double phase = 2 * Math.PI * progress;
        double fade = 1 - progress;
        return new Point(
            (int)Math.Round(Padding * fade * Math.Sin(4 * phase)),
            (int)Math.Round(6 * fade * Math.Sin(3 * phase)));
    }

    private void Animate(object sender, EventArgs args)
    {
        double elapsed = clock.Elapsed.TotalMilliseconds;
        if (elapsed >= DurationMs || (GetAsyncKeyState((int)Keys.Escape) & 0x8000) != 0)
        {
            Stop();
            return;
        }

        Point offset = OffsetAt(elapsed);
        foreach (ShakeOverlay overlay in overlays)
            overlay.SetOffset(offset);
    }

    internal void Stop()
    {
        timer.Stop();
        clock.Reset();
        foreach (ShakeOverlay overlay in overlays)
            overlay.Dispose();
        overlays.Clear();
        foreach (ScreenFrame frame in frames)
            frame.Dispose();
        frames.Clear();
    }

    public void Dispose()
    {
        Stop();
        timer.Dispose();
    }

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int virtualKey);
}

internal sealed class ShakeOverlay : Form
{
    private readonly ScreenFrame frame;
    private readonly MethodInvoker displayChanged;
    private Point offset;

    internal ShakeOverlay(ScreenFrame frame, MethodInvoker displayChanged)
    {
        this.frame = frame;
        this.displayChanged = displayChanged;
        AutoScaleMode = AutoScaleMode.None;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        TopMost = true;
        Bounds = frame.Bounds;
    }

    protected override bool ShowWithoutActivation
    {
        get { return true; }
    }

    protected override CreateParams CreateParams
    {
        get
        {
            const int WsExNoActivate = 0x08000000;
            const int WsExToolWindow = 0x00000080;
            CreateParams parameters = base.CreateParams;
            parameters.ExStyle |= WsExNoActivate | WsExToolWindow;
            return parameters;
        }
    }

    internal void SetOffset(Point next)
    {
        if (offset == next)
            return;

        offset = next;
        Invalidate();
    }

    protected override void OnPaintBackground(PaintEventArgs args)
    {
    }

    protected override void OnPaint(PaintEventArgs args)
    {
        frame.Draw(args.Graphics, offset);
    }

    protected override void WndProc(ref Message message)
    {
        const int WmMouseActivate = 0x0021;
        const int MaNoActivateAndEat = 4;
        const int WmDisplayChange = 0x007e;

        if (message.Msg == WmMouseActivate)
        {
            message.Result = new IntPtr(MaNoActivateAndEat);
            return;
        }

        if (message.Msg == WmDisplayChange && Visible)
            BeginInvoke(displayChanged);

        base.WndProc(ref message);
    }
}
