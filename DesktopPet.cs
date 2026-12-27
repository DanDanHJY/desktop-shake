using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Windows.Forms;

internal sealed class DesktopPet : Form
{
    private readonly Bitmap sprite;
    private readonly Timer timer = new Timer { Interval = 16 };
    private readonly Stopwatch animation = new Stopwatch();
    private readonly Stopwatch clickTime = new Stopwatch();
    private Point restingAt;
    private Point pressedAt;
    private Point lastClick;
    private bool dragging;
    private int bounceDelay;

    internal event Action Poked;

    internal DesktopPet()
    {
        AutoScaleMode = AutoScaleMode.None;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        TopMost = true;
        Cursor = Cursors.Hand;
        DoubleBuffered = true;
        float scale;
        using (var graphics = Graphics.FromHwnd(IntPtr.Zero))
            scale = graphics.DpiY / 96f;
        using (Stream stream = typeof(DesktopPet).Assembly.GetManifestResourceStream("Heelo.DesktopPet.png"))
        using (var source = new Bitmap(stream))
        {
            sprite = new Bitmap(Math.Max(1, (int)(144 * scale * source.Width / source.Height)), Math.Max(1, (int)(144 * scale)));
            using (var graphics = Graphics.FromImage(sprite))
            {
                graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
                graphics.DrawImage(source, 0, 0, sprite.Width, sprite.Height);
            }
        }
        ClientSize = sprite.Size;
        Region = SpriteRegion(sprite);
        Rectangle area = Screen.PrimaryScreen.WorkingArea;
        restingAt = new Point(area.Right - Width - 20, area.Bottom - Height - 20);
        Location = KeepOnScreen(restingAt, area);
        restingAt = Location;
        timer.Tick += Animate;
    }

    protected override bool ShowWithoutActivation { get { return true; } }

    protected override CreateParams CreateParams
    {
        get
        {
            CreateParams parameters = base.CreateParams;
            parameters.ExStyle |= 0x08000000 | 0x00000080; // WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW
            return parameters;
        }
    }

    internal void Bounce(int delay)
    {
        if (!Visible || Capture)
            return;
        bounceDelay = delay;
        animation.Restart();
        timer.Start();
    }

    protected override void OnVisibleChanged(EventArgs e)
    {
        if (Visible)
        {
            restingAt = KeepOnScreen(restingAt, Screen.FromPoint(restingAt).WorkingArea);
            Location = restingAt;
        }
        else
        {
            StopBounce();
            clickTime.Reset();
        }
        base.OnVisibleChanged(e);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.DrawImageUnscaled(sprite, Point.Empty);
        base.OnPaint(e);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left)
            return;
        pressedAt = Cursor.Position;
        dragging = false;
        Capture = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (!Capture || (e.Button & MouseButtons.Left) == 0)
            return;
        Point current = Cursor.Position;
        if (!dragging && !Near(pressedAt, current, SystemInformation.DragSize))
        {
            dragging = true;
            clickTime.Reset();
            timer.Stop();
            animation.Reset();
            restingAt = Location;
        }
        if (!dragging)
            return;
        Location = KeepOnScreen(new Point(restingAt.X + current.X - pressedAt.X,
            restingAt.Y + current.Y - pressedAt.Y), Screen.FromPoint(current).WorkingArea);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button != MouseButtons.Left)
            return;
        Capture = false;
        if (dragging)
        {
            restingAt = Location;
            dragging = false;
            return;
        }
        if (!Region.IsVisible(e.Location))
        {
            clickTime.Reset();
            return;
        }
        Point current = PointToScreen(e.Location);
        if (clickTime.IsRunning && clickTime.ElapsedMilliseconds <= SystemInformation.DoubleClickTime &&
            Near(lastClick, current, SystemInformation.DoubleClickSize))
        {
            clickTime.Reset();
            if (Poked != null)
                Poked();
        }
        else
        {
            lastClick = current;
            clickTime.Restart();
        }
    }

    private void Animate(object sender, EventArgs e)
    {
        double progress = (animation.ElapsedMilliseconds - bounceDelay) / 320.0;
        if (progress < 0 || Capture)
            return;
        if (progress >= 1)
        {
            StopBounce();
            return;
        }
        int offset = (int)Math.Round(Height * 0.12 * Math.Sin(Math.PI * progress));
        int top = Screen.FromPoint(restingAt).WorkingArea.Top;
        Location = new Point(restingAt.X, Math.Max(top, restingAt.Y - offset));
    }

    private void StopBounce()
    {
        timer.Stop();
        animation.Reset();
        Location = restingAt;
    }

    private Point KeepOnScreen(Point point, Rectangle area)
    {
        return new Point(Math.Max(area.Left, Math.Min(point.X, area.Right - Width)),
            Math.Max(area.Top, Math.Min(point.Y, area.Bottom - Height)));
    }

    private static bool Near(Point center, Point point, Size size)
    {
        return Math.Abs(center.X - point.X) <= size.Width / 2 && Math.Abs(center.Y - point.Y) <= size.Height / 2;
    }

    private static Region SpriteRegion(Bitmap bitmap)
    {
        using (var path = new GraphicsPath())
        {
            for (int y = 0; y < bitmap.Height; y++)
            {
                int x = 0;
                while (x < bitmap.Width)
                {
                    while (x < bitmap.Width && bitmap.GetPixel(x, y).A < 128)
                        x++;
                    int start = x;
                    while (x < bitmap.Width && bitmap.GetPixel(x, y).A >= 128)
                        x++;
                    if (x > start)
                        path.AddRectangle(new Rectangle(start, y, x - start, 1));
                }
            }
            return new Region(path);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !IsDisposed)
        {
            Hide();
            timer.Dispose();
            sprite.Dispose();
        }
        base.Dispose(disposing);
    }
}
