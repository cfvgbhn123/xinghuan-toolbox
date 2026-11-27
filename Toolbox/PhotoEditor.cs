using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.ComponentModel;
using System.Runtime.InteropServices;

namespace OrbitToolbox;

/// <summary>Editors return a new bitmap; the supplied image is never changed.</summary>
internal static class PhotoEditor
{
    public static Bitmap? Resize(IWin32Window owner, Image source)
    {
        using var dialog = Dialog("调整尺寸", new Size(640, 470));
        var preview = new EditorPreview { Dock = DockStyle.Fill, Image = source };
        var options = new TableLayoutPanel { Dock = DockStyle.Bottom, Height = 150, ColumnCount = 4, RowCount = 3, Padding = new(20, 8, 20, 4), BackColor = Ui.Side };
        options.ColumnStyles.Add(new(SizeType.Absolute, 70)); options.ColumnStyles.Add(new(SizeType.Percent, 50));
        options.ColumnStyles.Add(new(SizeType.Absolute, 70)); options.ColumnStyles.Add(new(SizeType.Percent, 50));
        options.RowStyles.Add(new(SizeType.Absolute, 36)); options.RowStyles.Add(new(SizeType.Absolute, 36)); options.RowStyles.Add(new(SizeType.Absolute, 40));
        var width = Number(source.Width); var height = Number(source.Height);
        var ratio = new CheckBox { Text = "锁定宽高比", Checked = true, AutoSize = true, Dock = DockStyle.Fill, ForeColor = Ui.Text };
        var method = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill, FlatStyle = FlatStyle.Flat, BackColor = Ui.Card, ForeColor = Ui.Text };
        method.Items.AddRange(["平滑（照片）", "最近邻（像素图）"]); method.SelectedIndex = 0;
        var estimate = Ui.Label("", 9, Ui.Muted); estimate.Dock = DockStyle.Fill;
        options.Controls.Add(FieldLabel("宽度"), 0, 0); options.Controls.Add(width, 1, 0);
        options.Controls.Add(FieldLabel("高度"), 2, 0); options.Controls.Add(height, 3, 0);
        options.Controls.Add(ratio, 0, 1); options.SetColumnSpan(ratio, 2); options.Controls.Add(method, 2, 1); options.SetColumnSpan(method, 2);
        options.Controls.Add(estimate, 0, 2); options.SetColumnSpan(estimate, 4);
        bool changing = false;
        void DimensionsChanged(bool isWidth)
        {
            if (changing) return;
            changing = true;
            try
            {
                if (ratio.Checked)
                {
                    if (isWidth) height.Value = Math.Clamp(decimal.Round(width.Value * source.Height / source.Width), height.Minimum, height.Maximum);
                    else width.Value = Math.Clamp(decimal.Round(height.Value * source.Width / source.Height), width.Minimum, width.Maximum);
                }
                decimal memory = width.Value * height.Value * 4 / 1024 / 1024;
                estimate.Text = $"原图 {source.Width:N0} × {source.Height:N0} 像素    ·    输出约 {memory:0.#} MB（未压缩）";
                estimate.ForeColor = memory > 480 ? Ui.Pink : Ui.Muted;
            }
            finally { changing = false; }
        }
        width.ValueChanged += (_, _) => DimensionsChanged(true); height.ValueChanged += (_, _) => DimensionsChanged(false);
        ratio.CheckedChanged += (_, _) => DimensionsChanged(true); DimensionsChanged(true);
        Bitmap? result = null;
        var buttons = Buttons(dialog, "应用尺寸", () =>
        {
            int w = (int)width.Value, h = (int)height.Value;
            return TryApply(dialog, () => result = ResizeBitmap(source, w, h, method.SelectedIndex == 1));
        });
        dialog.Controls.Add(preview); dialog.Controls.Add(options); dialog.Controls.Add(buttons);
        return dialog.ShowDialog(owner) == DialogResult.OK ? result : null;
    }

    public static Bitmap? Adjust(IWin32Window owner, Image source)
    {
        using var dialog = Dialog("亮度与色彩", new Size(800, 640));
        using var sample = MakeSample(source, 1100, 650);
        var preview = new EditorPreview { Dock = DockStyle.Fill, Image = sample };
        var options = new TableLayoutPanel { Dock = DockStyle.Bottom, Height = 160, ColumnCount = 3, RowCount = 4, Padding = new(20, 8, 20, 4), BackColor = Ui.Side };
        options.ColumnStyles.Add(new(SizeType.Absolute, 82)); options.ColumnStyles.Add(new(SizeType.Percent, 100)); options.ColumnStyles.Add(new(SizeType.Absolute, 65));
        var brightness = Slider(); var contrast = Slider(); var saturation = Slider();
        AddSlider(options, "亮度", brightness, 0); AddSlider(options, "对比度", contrast, 1); AddSlider(options, "饱和度", saturation, 2);
        var original = new CheckBox { Text = "查看原图", AutoSize = true, Dock = DockStyle.Fill, ForeColor = Ui.Text };
        options.Controls.Add(original, 0, 3); options.SetColumnSpan(original, 2);
        var reset = Ui.Button("重置", () => { brightness.Value = 0; contrast.Value = 0; saturation.Value = 0; });
        reset.Height = 28; reset.Dock = DockStyle.Fill; reset.Margin = new(0); options.Controls.Add(reset, 2, 3);
        using var debounce = new System.Windows.Forms.Timer { Interval = 70 };
        Bitmap? adjusted = null;
        void RefreshPreview()
        {
            debounce.Stop();
            if (original.Checked) { preview.Image = sample; preview.Invalidate(); return; }
            try
            {
                var next = AdjustBitmap(sample, brightness.Value, contrast.Value, saturation.Value);
                preview.Image = next; adjusted?.Dispose(); adjusted = next; preview.Invalidate();
            }
            catch (Exception ex) when (IsImageError(ex)) { preview.Image = sample; preview.Invalidate(); }
        }
        foreach (var track in new[] { brightness, contrast, saturation }) track.ValueChanged += (_, _) => { debounce.Stop(); debounce.Start(); };
        debounce.Tick += (_, _) => RefreshPreview(); original.CheckedChanged += (_, _) => RefreshPreview();
        Bitmap? result = null;
        var buttons = Buttons(dialog, "应用调整", () => TryApply(dialog, () => result = AdjustBitmap(source, brightness.Value, contrast.Value, saturation.Value)));
        dialog.Controls.Add(preview); dialog.Controls.Add(options); dialog.Controls.Add(buttons);
        try { return dialog.ShowDialog(owner) == DialogResult.OK ? result : null; }
        finally { preview.Image = null; adjusted?.Dispose(); }
    }

    public static Bitmap? Crop(IWin32Window owner, Image source)
    {
        using var dialog = Dialog("裁剪图片", new Size(900, 680));
        var crop = new CropPreview(source) { Dock = DockStyle.Fill };
        var hint = Ui.Label("拖动鼠标框选裁剪区域，再次拖动可重新框选。原图不会被覆盖。", 9, Ui.Muted); hint.Dock = DockStyle.Top; hint.Height = 42; hint.Padding = new(18, 0, 10, 0);
        var info = Ui.Label("", 9, Ui.Cyan); info.Dock = DockStyle.Bottom; info.Height = 28; info.Padding = new(18, 0, 0, 0);
        void UpdateInfo() { var r = crop.Selection; info.Text = $"裁剪区域：{r.Width:N0} × {r.Height:N0} 像素    ·    左上角 {r.X:N0}, {r.Y:N0}"; }
        crop.SelectionChanged += (_, _) => UpdateInfo(); UpdateInfo();
        Bitmap? result = null;
        var buttons = Buttons(dialog, "应用裁剪", () => TryApply(dialog, () =>
        {
            var selected = crop.Selection;
            if (selected.Width < 1 || selected.Height < 1) throw new ArgumentException("请先拖动鼠标选择裁剪区域。");
            PhotoCanvas.CheckImageSize(selected.Width, selected.Height);
            var output = new Bitmap(selected.Width, selected.Height, PixelFormat.Format32bppArgb);
            try
            {
                using var g = Graphics.FromImage(output); g.CompositingMode = CompositingMode.SourceCopy;
                g.DrawImage(source, new Rectangle(0, 0, output.Width, output.Height), selected, GraphicsUnit.Pixel);
                result = output;
            }
            catch { output.Dispose(); throw; }
        }));
        var selectAll = Ui.Button("重新选择整图", crop.SelectAll); selectAll.Width = 128; selectAll.Dock = DockStyle.Left; buttons.Controls.Add(selectAll);
        dialog.Controls.Add(crop); dialog.Controls.Add(hint); dialog.Controls.Add(info); dialog.Controls.Add(buttons);
        return dialog.ShowDialog(owner) == DialogResult.OK ? result : null;
    }

    internal static Bitmap ResizeBitmap(Image source, int width, int height, bool nearest = false)
    {
        PhotoCanvas.CheckImageSize(width, height);
        var result = new Bitmap(width, height, PixelFormat.Format32bppArgb);
        try
        {
            CopyResolution(source, result);
            using var g = Graphics.FromImage(result);
            using var attributes = new ImageAttributes(); attributes.SetWrapMode(WrapMode.TileFlipXY);
            g.CompositingMode = CompositingMode.SourceCopy;
            g.CompositingQuality = CompositingQuality.HighQuality;
            g.InterpolationMode = nearest ? InterpolationMode.NearestNeighbor : InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            g.DrawImage(source, new Rectangle(0, 0, width, height), 0, 0, source.Width, source.Height, GraphicsUnit.Pixel, attributes);
            return result;
        }
        catch { result.Dispose(); throw; }
    }

    internal static Bitmap AdjustBitmap(Image source, int brightness, int contrast, int saturation)
    {
        PhotoCanvas.CheckImageSize(source.Width, source.Height);
        float b = Math.Clamp(brightness, -100, 100) / 100f;
        float c = 1 + Math.Clamp(contrast, -100, 100) / 100f;
        float s = 1 + Math.Clamp(saturation, -100, 100) / 100f;
        float r = .2126f * (1 - s), g = .7152f * (1 - s), blue = .0722f * (1 - s);
        float offset = .5f * (1 - c) + b;
        var matrix = new ColorMatrix(new[]
        {
            new[] { (r + s) * c, r * c, r * c, 0f, 0f },
            new[] { g * c, (g + s) * c, g * c, 0f, 0f },
            new[] { blue * c, blue * c, (blue + s) * c, 0f, 0f },
            new[] { 0f, 0f, 0f, 1f, 0f },
            new[] { offset, offset, offset, 0f, 1f }
        });
        var result = new Bitmap(source.Width, source.Height, PixelFormat.Format32bppArgb);
        try
        {
            CopyResolution(source, result);
            using var graphics = Graphics.FromImage(result); using var attributes = new ImageAttributes();
            attributes.SetColorMatrix(matrix); graphics.CompositingMode = CompositingMode.SourceCopy;
            graphics.DrawImage(source, new Rectangle(0, 0, result.Width, result.Height), 0, 0, source.Width, source.Height, GraphicsUnit.Pixel, attributes);
            return result;
        }
        catch { result.Dispose(); throw; }
    }

    static void CopyResolution(Image source, Bitmap target)
    {
        float x = source.HorizontalResolution, y = source.VerticalResolution;
        if (float.IsFinite(x) && float.IsFinite(y) && x > 0 && y > 0) target.SetResolution(x, y);
    }
    static Bitmap MakeSample(Image source, int maxWidth, int maxHeight)
    {
        double scale = Math.Min(1, Math.Min((double)maxWidth / source.Width, (double)maxHeight / source.Height));
        return ResizeBitmap(source, Math.Max(1, (int)(source.Width * scale)), Math.Max(1, (int)(source.Height * scale)));
    }
    static Form Dialog(string title, Size size) => new()
    {
        Text = "星环看图 · " + title, StartPosition = FormStartPosition.CenterParent, ClientSize = size,
        MinimumSize = new Size(580, 440), BackColor = Ui.Bg, ForeColor = Ui.Text, Font = Ui.Font(9),
        ShowInTaskbar = false, MaximizeBox = false, MinimizeBox = false, KeyPreview = true
    };
    static NumericUpDown Number(int value) => new()
    {
        Minimum = 1, Maximum = Math.Max(1_000_000, value), Value = value, ThousandsSeparator = true,
        Dock = DockStyle.Fill, BackColor = Ui.Card, ForeColor = Ui.Text, BorderStyle = BorderStyle.FixedSingle, Margin = new(0, 3, 12, 0)
    };
    static Label FieldLabel(string text) { var label = Ui.Label(text + " px", 9, Ui.Muted); label.Dock = DockStyle.Fill; return label; }
    static TrackBar Slider() => new() { Minimum = -100, Maximum = 100, Value = 0, TickStyle = TickStyle.None, Dock = DockStyle.Fill, AutoSize = false, Height = 30, BackColor = Ui.Side, SmallChange = 1, LargeChange = 10 };
    static void AddSlider(TableLayoutPanel panel, string text, TrackBar slider, int row)
    {
        panel.RowStyles.Add(new(SizeType.Absolute, 34));
        var label = Ui.Label(text, 9, Ui.Muted); label.Dock = DockStyle.Fill;
        var value = Ui.Label("0", 9, Ui.Text); value.Dock = DockStyle.Fill; value.TextAlign = ContentAlignment.MiddleRight;
        slider.ValueChanged += (_, _) => value.Text = slider.Value.ToString("+0;-0;0");
        panel.Controls.Add(label, 0, row); panel.Controls.Add(slider, 1, row); panel.Controls.Add(value, 2, row);
    }
    static Panel Buttons(Form dialog, string title, Func<bool> apply)
    {
        var panel = new Panel { Dock = DockStyle.Bottom, Height = 62, Padding = new(18, 12, 18, 12), BackColor = Ui.Side };
        var cancel = Ui.Button("取消", () => dialog.DialogResult = DialogResult.Cancel); cancel.Dock = DockStyle.Right; cancel.Width = 90;
        var accept = Ui.Button(title, () => { if (apply()) dialog.DialogResult = DialogResult.OK; }, true); accept.Dock = DockStyle.Right; accept.Width = 120;
        panel.Controls.Add(cancel); panel.Controls.Add(new Panel { Dock = DockStyle.Right, Width = 10 }); panel.Controls.Add(accept);
        dialog.CancelButton = cancel; dialog.AcceptButton = accept; return panel;
    }
    static bool TryApply(Form dialog, Action action)
    {
        try { dialog.UseWaitCursor = true; action(); return true; }
        catch (Exception ex) when (IsImageError(ex)) { MessageBox.Show(dialog, ex.Message, "无法应用编辑", MessageBoxButtons.OK, MessageBoxIcon.Warning); return false; }
        finally { dialog.UseWaitCursor = false; }
    }
    static bool IsImageError(Exception ex) => ex is ArgumentException or OutOfMemoryException or ExternalException or IOException or InvalidOperationException;

    sealed class EditorPreview : Control
    {
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public Image? Image { get; set; }
        public EditorPreview() { DoubleBuffered = true; BackColor = Ui.Bg; SetStyle(ControlStyles.ResizeRedraw, true); }
        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(BackColor);
            if (Image is not Image image) return;
            var target = PreviewBounds(ClientSize, image.Size);
            DrawImage(e.Graphics, image, target);
        }
    }

    static RectangleF PreviewBounds(Size size, Size imageSize)
    {
        float scale = Math.Min((float)Math.Max(1, size.Width - 32) / imageSize.Width, (float)Math.Max(1, size.Height - 32) / imageSize.Height);
        return new((size.Width - imageSize.Width * scale) / 2, (size.Height - imageSize.Height * scale) / 2, imageSize.Width * scale, imageSize.Height * scale);
    }
    static void DrawImage(Graphics g, Image image, RectangleF target)
    {
        using var pattern = new HatchBrush(HatchStyle.LargeCheckerBoard, Color.FromArgb(52, 57, 66), Color.FromArgb(38, 43, 52));
        g.FillRectangle(pattern, target);
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.Half;
        g.DrawImage(image, target, new RectangleF(0, 0, image.Width, image.Height), GraphicsUnit.Pixel);
    }

    sealed class CropPreview : Control
    {
        readonly Image source;
        Rectangle selection;
        Point start;
        bool selecting;
        public Rectangle Selection => selection;
        public event EventHandler? SelectionChanged;
        public CropPreview(Image source)
        {
            this.source = source; selection = new(Point.Empty, source.Size);
            DoubleBuffered = true; BackColor = Ui.Bg; Cursor = Cursors.Cross; SetStyle(ControlStyles.ResizeRedraw, true);
        }
        public void SelectAll() { selection = new(Point.Empty, source.Size); Invalidate(); SelectionChanged?.Invoke(this, EventArgs.Empty); }
        Point SourcePoint(Point point)
        {
            var r = PreviewBounds(ClientSize, source.Size);
            return new(Math.Clamp((int)Math.Round((point.X - r.X) * source.Width / r.Width), 0, source.Width),
                Math.Clamp((int)Math.Round((point.Y - r.Y) * source.Height / r.Height), 0, source.Height));
        }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e); if (e.Button != MouseButtons.Left || !PreviewBounds(ClientSize, source.Size).Contains(e.Location)) return;
            start = SourcePoint(e.Location); selecting = true; Capture = true;
        }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e); if (!selecting) return;
            Point end = SourcePoint(e.Location);
            selection = Rectangle.FromLTRB(Math.Min(start.X, end.X), Math.Min(start.Y, end.Y), Math.Max(start.X, end.X), Math.Max(start.Y, end.Y));
            Invalidate(); SelectionChanged?.Invoke(this, EventArgs.Empty);
        }
        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e); if (e.Button != MouseButtons.Left || !selecting) return;
            selecting = false; Capture = false;
        }
        protected override void OnMouseCaptureChanged(EventArgs e) { base.OnMouseCaptureChanged(e); if (!Capture) selecting = false; }
        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(BackColor); var target = PreviewBounds(ClientSize, source.Size); DrawImage(e.Graphics, source, target);
            float scale = target.Width / source.Width;
            var selected = new RectangleF(target.X + selection.X * scale, target.Y + selection.Y * scale, selection.Width * scale, selection.Height * scale);
            using var shade = new SolidBrush(Color.FromArgb(155, Color.Black));
            using var region = new Region(target); region.Exclude(selected); e.Graphics.FillRegion(shade, region);
            using var outline = new Pen(Ui.Cyan, 2); e.Graphics.DrawRectangle(outline, selected.X, selected.Y, selected.Width, selected.Height);
            if (selected.Width > 36 && selected.Height > 36)
            {
                using var guide = new Pen(Color.FromArgb(145, Color.White)) { DashStyle = DashStyle.Dash };
                for (int i = 1; i <= 2; i++)
                {
                    float x = selected.X + selected.Width * i / 3, y = selected.Y + selected.Height * i / 3;
                    e.Graphics.DrawLine(guide, x, selected.Top, x, selected.Bottom); e.Graphics.DrawLine(guide, selected.Left, y, selected.Right, y);
                }
            }
        }
    }
}
