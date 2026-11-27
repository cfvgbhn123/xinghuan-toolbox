using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace OrbitToolbox;

/// <summary>A zoomable, pannable image surface. Images passed in become owned by this control.</summary>
internal sealed class PhotoCanvas : Control
{
    internal const long MaximumImageBytes = 480L * 1024 * 1024;
    readonly List<Image> history = [];
    Image? savedImage;
    float zoom = 1;
    bool fit = true;
    PointF pan;
    bool dragging;
    Point dragStart;
    PointF panStart;

    public Image? CurrentImage => history.Count == 0 ? null : history[^1];
    public Size ImageSize => CurrentImage?.Size ?? Size.Empty;
    public bool CanUndo => history.Count > 1;
    public bool IsModified => CurrentImage != savedImage;
    public float ZoomPercent => ScaleFactor * 100;
    public event EventHandler? ViewChanged;

    public RectangleF ImageBounds
    {
        get
        {
            if (CurrentImage is not Image image) return RectangleF.Empty;
            float scale = ScaleFactor;
            float width = image.Width * scale, height = image.Height * scale;
            return new((ClientSize.Width - width) / 2 + pan.X, (ClientSize.Height - height) / 2 + pan.Y, width, height);
        }
    }

    float ScaleFactor => CurrentImage is not Image image ? 1 : fit
        ? Math.Min(1, Math.Max(0.0001f, Math.Min(Math.Max(1, ClientSize.Width - 24) / (float)image.Width, Math.Max(1, ClientSize.Height - 24) / (float)image.Height)))
        : zoom;

    public PhotoCanvas()
    {
        DoubleBuffered = true;
        SetStyle(ControlStyles.Selectable | ControlStyles.ResizeRedraw, true);
        BackColor = Ui.Card;
        TabStop = true;
        AccessibleName = "图片预览";
        AccessibleDescription = "滚轮缩放，按住鼠标左键拖动，0 适应窗口，1 原始大小，Ctrl+Z 撤销";
    }

    internal static void CheckImageSize(int width, int height)
    {
        if (width < 1 || height < 1 || (long)width * height > MaximumImageBytes / 4)
            throw new ArgumentException("图片尺寸过大，解码后的图片不能超过 480 MB。");
    }

    static long Bytes(Image image) => (long)image.Width * image.Height * 4;

    public void SetImage(Image? next)
    {
        if (ReferenceEquals(next, CurrentImage)) return;
        if (next != null)
        {
            try { CheckImageSize(next.Width, next.Height); }
            catch { next.Dispose(); throw; }
        }
        DisposeHistory();
        if (next != null) history.Add(next);
        savedImage = next;
        fit = true; zoom = 1; pan = PointF.Empty;
        Changed();
    }

    /// <summary>Consumes a decoded animation frame while preserving the current viewport.</summary>
    public void SetFrame(Image next)
    {
        ArgumentNullException.ThrowIfNull(next);
        // Validate before releasing the displayed image so a failed frame keeps the last valid preview.
        try { CheckImageSize(next.Width, next.Height); }
        catch { next.Dispose(); throw; }
        // A caller may re-use an image already owned by the undo history. Keep that image alive.
        foreach (var previous in history) if (!ReferenceEquals(previous, next)) previous.Dispose();
        history.Clear(); history.Add(next); savedImage = next;
        ClampPan(); Changed();
    }

    /// <summary>Consumes the supplied bitmap, including when an edit is rejected.</summary>
    public void ApplyEdit(Bitmap next)
    {
        if (ReferenceEquals(next, CurrentImage)) return;
        try
        {
            CheckImageSize(next.Width, next.Height);
            if (history.Count == 0) { SetImage(next); return; }
            if (Bytes(history[0]) + Bytes(next) > MaximumImageBytes)
                throw new InvalidOperationException("这张图片太大，无法同时保留原图和编辑结果。请先缩小图片尺寸后再编辑。");
            // Keep the original for Reset and bound the combined undo memory.
            while (history.Count > 1 && (history.Count >= 10 || history.Sum(Bytes) + Bytes(next) > MaximumImageBytes))
            {
                history[1].Dispose(); history.RemoveAt(1);
            }
            history.Add(next);
        }
        catch { next.Dispose(); throw; }
        ClampPan();
        Changed();
    }

    public Bitmap CopyImage()
    {
        if (CurrentImage is not Image image) throw new InvalidOperationException("请先选择一张图片。");
        CheckImageSize(image.Width, image.Height);
        var copy = new Bitmap(image.Width, image.Height, PixelFormat.Format32bppArgb);
        try
        {
            using var g = Graphics.FromImage(copy);
            g.CompositingMode = CompositingMode.SourceCopy;
            g.DrawImage(image, new Rectangle(0, 0, copy.Width, copy.Height), 0, 0, image.Width, image.Height, GraphicsUnit.Pixel);
            return copy;
        }
        catch { copy.Dispose(); throw; }
    }

    public void Fit() { fit = true; pan = PointF.Empty; Changed(); }
    public void Actual() { fit = false; zoom = 1; pan = PointF.Empty; ClampPan(); Changed(); }
    public void ZoomIn() => ZoomAt(1.25f, new Point(ClientSize.Width / 2, ClientSize.Height / 2));
    public void ZoomOut() => ZoomAt(0.8f, new Point(ClientSize.Width / 2, ClientSize.Height / 2));
    public void MarkSaved() { savedImage = CurrentImage; Changed(); }

    public void Rotate(int degrees)
    {
        if (CurrentImage == null) return;
        int rotation = ((degrees % 360) + 360) % 360;
        if (rotation == 0) return;
        if (rotation is not (90 or 180 or 270)) throw new ArgumentException("仅支持 90 度的倍数。", nameof(degrees));
        var copy = CopyImage();
        try { copy.RotateFlip(rotation switch { 90 => RotateFlipType.Rotate90FlipNone, 180 => RotateFlipType.Rotate180FlipNone, _ => RotateFlipType.Rotate270FlipNone }); }
        catch { copy.Dispose(); throw; }
        ApplyEdit(copy);
    }

    public void Flip(bool horizontal)
    {
        if (CurrentImage == null) return;
        var copy = CopyImage();
        try { copy.RotateFlip(horizontal ? RotateFlipType.RotateNoneFlipX : RotateFlipType.RotateNoneFlipY); }
        catch { copy.Dispose(); throw; }
        ApplyEdit(copy);
    }

    public void Undo()
    {
        if (!CanUndo) return;
        history[^1].Dispose(); history.RemoveAt(history.Count - 1);
        ClampPan(); Changed();
    }

    public void Reset()
    {
        if (!CanUndo) return;
        for (int i = history.Count - 1; i > 0; i--) { history[i].Dispose(); history.RemoveAt(i); }
        Fit();
    }

    void ZoomAt(float factor, Point anchor)
    {
        if (CurrentImage is not Image image) return;
        RectangleF before = ImageBounds;
        float previousScale = ScaleFactor;
        float sourceX = (anchor.X - before.X) / previousScale, sourceY = (anchor.Y - before.Y) / previousScale;
        fit = false;
        zoom = Math.Clamp(previousScale * factor, 0.005f, 32f);
        pan = new(anchor.X - sourceX * zoom - (ClientSize.Width - image.Width * zoom) / 2,
            anchor.Y - sourceY * zoom - (ClientSize.Height - image.Height * zoom) / 2);
        ClampPan(); Changed();
    }

    void ClampPan()
    {
        if (CurrentImage is not Image image) { pan = PointF.Empty; return; }
        float scale = ScaleFactor;
        float maximumX = Math.Max(0, (image.Width * scale - ClientSize.Width) / 2);
        float maximumY = Math.Max(0, (image.Height * scale - ClientSize.Height) / 2);
        pan = new(Math.Clamp(pan.X, -maximumX, maximumX), Math.Clamp(pan.Y, -maximumY, maximumY));
    }

    void Changed() { Invalidate(); ViewChanged?.Invoke(this, EventArgs.Empty); }

    protected override void OnResize(EventArgs e) { base.OnResize(e); ClampPan(); Changed(); }
    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        ZoomAt(MathF.Pow(1.2f, e.Delta / 120f), e.Location);
    }
    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e); Focus();
        if (e.Button != MouseButtons.Left || CurrentImage == null) return;
        dragging = true; dragStart = e.Location; panStart = pan; Capture = true; Cursor = Cursors.SizeAll;
    }
    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (!dragging) return;
        pan = new(panStart.X + e.X - dragStart.X, panStart.Y + e.Y - dragStart.Y);
        ClampPan(); Invalidate();
    }
    protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); if (e.Button == MouseButtons.Left) EndDrag(); }
    protected override void OnMouseCaptureChanged(EventArgs e) { base.OnMouseCaptureChanged(e); if (!Capture) EndDrag(); }
    void EndDrag() { dragging = false; Cursor = Cursors.Default; if (Capture) Capture = false; }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled) return;
        if (e.KeyCode is Keys.Add or Keys.Oemplus) ZoomIn();
        else if (e.KeyCode is Keys.Subtract or Keys.OemMinus) ZoomOut();
        else if (e.KeyCode is Keys.D0 or Keys.NumPad0) Fit();
        else if (e.KeyCode is Keys.D1 or Keys.NumPad1) Actual();
        else if (e.Control && e.KeyCode == Keys.Z) Undo();
        else return;
        e.Handled = true; e.SuppressKeyPress = true;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.Clear(BackColor);
        if (CurrentImage is not Image image)
        {
            using var font = Ui.Font(12);
            TextRenderer.DrawText(e.Graphics, "选择图片开始预览", font, ClientRectangle, Ui.Muted, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            return;
        }
        var target = ImageBounds;
        var state = e.Graphics.Save();
        try
        {
            e.Graphics.SetClip(target);
            using var light = new SolidBrush(Color.FromArgb(48, 53, 62));
            using var dark = new SolidBrush(Color.FromArgb(36, 41, 50));
            e.Graphics.FillRectangle(dark, ClientRectangle);
            const int tile = 12;
            var visible = Rectangle.Intersect(ClientRectangle, Rectangle.Ceiling(target));
            for (int y = visible.Top / tile * tile; y < visible.Bottom; y += tile)
                for (int x = visible.Left / tile * tile; x < visible.Right; x += tile)
                    if (((x / tile + y / tile) & 1) == 0) e.Graphics.FillRectangle(light, x, y, tile, tile);
            e.Graphics.InterpolationMode = ScaleFactor >= 4 ? InterpolationMode.NearestNeighbor : InterpolationMode.HighQualityBicubic;
            e.Graphics.PixelOffsetMode = PixelOffsetMode.Half;
            e.Graphics.DrawImage(image, target, new RectangleF(0, 0, image.Width, image.Height), GraphicsUnit.Pixel);
        }
        finally { e.Graphics.Restore(state); }
        using var border = new Pen(Ui.Border);
        e.Graphics.DrawRectangle(border, target.X - 1, target.Y - 1, target.Width + 1, target.Height + 1);
    }

    void DisposeHistory()
    {
        foreach (var image in history) image.Dispose();
        history.Clear(); savedImage = null;
    }
    protected override void Dispose(bool disposing) { if (disposing) DisposeHistory(); base.Dispose(disposing); }
}
