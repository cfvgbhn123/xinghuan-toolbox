using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using NetSentinel;

namespace OrbitToolbox;

// Per-pixel alpha keeps the emblem faint while the speed text remains readable.
internal sealed class SpeedBall : Form
{
    internal const float EmblemOpacity = .15f;
    readonly Bitmap emblem;
    readonly ContextMenuStrip menu = new();
    Point? dragStart;
    Point origin;
    double upload, download;
    public event Action? Dismissed;
    public event Action? OpenRequested;
    public event Action<Point>? PositionChanged;
    public SpeedBall(Point? savedPosition)
    {
        using var stream = typeof(SpeedBall).Assembly.GetManifestResourceStream("OrbitToolbox.assets.GdiSpeed.png")!;
        emblem = new Bitmap(stream);
        Text = "星环工具箱 · 实时网速";
        FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; TopMost = true;
        AutoScaleMode = AutoScaleMode.None; StartPosition = FormStartPosition.Manual;
        ClientSize = new(152, 152);
        var area = Screen.PrimaryScreen!.WorkingArea;
        Location = Clamp(savedPosition ?? new Point(area.Right - Width - 24, area.Bottom - Height - 24));
        menu.Items.Add("打开星环工具箱", null, (_, _) => OpenRequested?.Invoke());
        menu.Items.Add("关闭悬浮球", null, (_, _) => Dismiss());
        ContextMenuStrip = menu;
        AccessibleName = "实时网速悬浮球；拖动移动，右键关闭，双击打开工具箱";
    }
    protected override bool ShowWithoutActivation => true;
    protected override CreateParams CreateParams { get { var p = base.CreateParams; p.ExStyle |= 0x80000 | 0x80; return p; } }
    protected override void OnShown(EventArgs e) { base.OnShown(e); Render(); }
    internal void SetRates(double up, double down)
    {
        upload = up; download = down;
        AccessibleDescription = $"上传 {Units.Rate(up)}，下载 {Units.Rate(down)}";
        if (Visible) Render();
    }
    internal Bitmap Frame()
    {
        var bitmap = new Bitmap(Width, Height, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bitmap);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        using (var clip = new GraphicsPath())
        using (var attributes = new ImageAttributes())
        {
            clip.AddEllipse(1, 1, Width - 2, Height - 2); g.SetClip(clip);
            attributes.SetColorMatrix(new ColorMatrix { Matrix33 = EmblemOpacity });
            g.DrawImage(emblem, new Rectangle(0, 0, Width, Height), 0, 0, emblem.Width, emblem.Height, GraphicsUnit.Pixel, attributes);
            g.ResetClip();
        }
        using var font = new Font("Microsoft YaHei UI", 11, FontStyle.Bold, GraphicsUnit.Pixel);
        using var format = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        void Line(string text, int y)
        {
            using var path = new GraphicsPath();
            path.AddString(text, font.FontFamily, (int)font.Style, font.Size, new Rectangle(0, y, Width, 25), format);
            using var outline = new Pen(Color.FromArgb(230, 0, 25, 0), 2.5f) { LineJoin = LineJoin.Round };
            g.DrawPath(outline, path);
            using var green = new SolidBrush(Color.Lime); g.FillPath(green, path);
        }
        Line("↑ 上传 " + Units.Rate(upload), Height / 2 - 26);
        Line("↓ 下载 " + Units.Rate(download), Height / 2 + 1);
        return bitmap;
    }
    void Render()
    {
        if (!IsHandleCreated || IsDisposed) return;
        using var bitmap = Frame();
        var screen = GetDC(IntPtr.Zero); var dc = CreateCompatibleDC(screen);
        IntPtr hBitmap = IntPtr.Zero, old = IntPtr.Zero;
        try
        {
            hBitmap = bitmap.GetHbitmap(Color.FromArgb(0)); old = SelectObject(dc, hBitmap);
            var position = new NativePoint(Left, Top); var source = new NativePoint(0, 0); var size = new NativePoint(Width, Height);
            var blend = new Blend { SourceConstantAlpha = 255, AlphaFormat = 1 };
            if (!UpdateLayeredWindow(Handle, screen, ref position, ref size, dc, ref source, 0, ref blend, 2))
                throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        }
        finally
        {
            if (old != IntPtr.Zero) SelectObject(dc, old);
            if (hBitmap != IntPtr.Zero) DeleteObject(hBitmap);
            DeleteDC(dc); ReleaseDC(IntPtr.Zero, screen);
        }
    }
    internal Point Clamp(Point point)
    {
        var area = Screen.FromPoint(new Point(point.X + Width / 2, point.Y + Height / 2)).WorkingArea;
        return new(Math.Clamp(point.X, area.Left, Math.Max(area.Left, area.Right - Width)), Math.Clamp(point.Y, area.Top, Math.Max(area.Top, area.Bottom - Height)));
    }
    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button == MouseButtons.Left) { dragStart = Cursor.Position; origin = Location; Capture = true; }
    }
    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (dragStart is {} start && e.Button == MouseButtons.Left) Location = Clamp(origin + new Size(Cursor.Position.X - start.X, Cursor.Position.Y - start.Y));
    }
    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (dragStart == null) return;
        dragStart = null; Capture = false; Location = Clamp(Location); PositionChanged?.Invoke(Location);
    }
    protected override void OnMouseDoubleClick(MouseEventArgs e) { base.OnMouseDoubleClick(e); if (e.Button == MouseButtons.Left) OpenRequested?.Invoke(); }
    internal void Dismiss() { Hide(); Dismissed?.Invoke(); }
    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; Dismiss(); }
        base.OnFormClosing(e);
    }
    protected override void Dispose(bool disposing) { if (disposing) { emblem.Dispose(); menu.Dispose(); } base.Dispose(disposing); }
    [StructLayout(LayoutKind.Sequential)] struct NativePoint(int x, int y) { public int X = x, Y = y; }
    [StructLayout(LayoutKind.Sequential, Pack = 1)] struct Blend { public byte BlendOp, BlendFlags, SourceConstantAlpha, AlphaFormat; }
    [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr window);
    [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr window, IntPtr dc);
    [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr obj);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);
    [DllImport("user32.dll", SetLastError = true)] static extern bool UpdateLayeredWindow(IntPtr window, IntPtr screen, ref NativePoint position, ref NativePoint size, IntPtr dc, ref NativePoint source, uint key, ref Blend blend, uint flags);
}
