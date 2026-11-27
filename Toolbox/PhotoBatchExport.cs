using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace OrbitToolbox;

/// <summary>Converts files into new, uniquely named outputs. Source files are never modified.</summary>
internal static class PhotoBatchExport
{
    const long MaximumWorkingBytes = 480L * 1024 * 1024;

    public static void Show(IWin32Window owner, string[] paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        if (paths.Length == 0) { MessageBox.Show(owner, "请先选择需要导出的图片。", "批量转换与缩放"); return; }
        using var dialog = new ExportDialog(paths.Distinct(StringComparer.OrdinalIgnoreCase).ToArray());
        dialog.ShowDialog(owner);
    }

    /// <summary>Exports the first frame/page. Zero bounds retain size; positive bounds only shrink.</summary>
    internal static string ExportOne(string source, string destination, int maxWidth = 0, int maxHeight = 0, int quality = 90)
    {
        if (maxWidth < 0 || maxHeight < 0) throw new ArgumentOutOfRangeException(nameof(maxWidth), "最大宽高不能为负数。");
        if (quality is < 1 or > 100) throw new ArgumentOutOfRangeException(nameof(quality), "JPEG 质量须在 1–100 之间。");
        string target = Path.GetFullPath(destination);
        string extension = Path.GetExtension(target).ToLowerInvariant();
        ImageFormat format = extension switch
        {
            ".jpg" or ".jpeg" => ImageFormat.Jpeg, ".png" => ImageFormat.Png,
            ".bmp" => ImageFormat.Bmp, ".tif" or ".tiff" => ImageFormat.Tiff,
            _ => throw new ArgumentException("输出格式须为 JPEG、PNG、BMP 或 TIFF。", nameof(destination))
        };
        string folder = Path.GetDirectoryName(target)!;
        using var original = PhotoImaging.Load(source, 0);
        double scale = 1;
        if (maxWidth > 0) scale = Math.Min(scale, (double)maxWidth / original.Width);
        if (maxHeight > 0) scale = Math.Min(scale, (double)maxHeight / original.Height);
        int width = Math.Max(1, (int)Math.Floor(original.Width * scale));
        int height = Math.Max(1, (int)Math.Floor(original.Height * scale));
        bool opaque = format.Guid == ImageFormat.Jpeg.Guid || format.Guid == ImageFormat.Bmp.Guid;
        bool render = opaque || width != original.Width || height != original.Height;
        long workingBytes = (long)original.Width * original.Height * 4 + (render ? (long)width * height * (opaque ? 3 : 4) : 0);
        if (workingBytes > MaximumWorkingBytes) throw new InvalidOperationException("本次转换预计占用超过 480 MB 位图内存，请降低最大宽高后重试。");
        using var rendered = render ? Render(original, width, height, opaque) : null;
        Image output = rendered ?? original;
        Directory.CreateDirectory(folder);
        string temporary = Path.Combine(folder, ".orbit-export-" + Guid.NewGuid().ToString("N") + ".tmp");
        bool ownsTemporary = false;
        try
        {
            using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                ownsTemporary = true;
                if (format.Guid == ImageFormat.Jpeg.Guid)
                {
                    var codec = ImageCodecInfo.GetImageEncoders().First(c => c.FormatID == ImageFormat.Jpeg.Guid);
                    using var parameters = new EncoderParameters(1);
                    parameters.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, (long)quality);
                    output.Save(file, codec, parameters);
                }
                else output.Save(file, format);
                file.Flush(true);
            }
            // File.Move(..., false) is the final conflict check. A competing writer can never be overwritten.
            for (int suffix = 0; suffix < 1_000_000; suffix++)
            {
                string candidate = suffix == 0 ? target : Path.Combine(folder, Path.GetFileNameWithoutExtension(target) + "-" + suffix.ToString("D3") + extension);
                try { File.Move(temporary, candidate, false); ownsTemporary = false; return candidate; }
                catch (IOException) when (File.Exists(candidate) || Directory.Exists(candidate)) { }
            }
            throw new IOException("同名输出过多，请选择其他目标文件夹或名称。");
        }
        finally
        {
            // Only this operation's CreateNew temporary file is eligible for cleanup.
            if (ownsTemporary)
            {
                try { File.Delete(temporary); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }

    static Bitmap Render(Image source, int width, int height, bool opaque)
    {
        var result = new Bitmap(width, height, opaque ? PixelFormat.Format24bppRgb : PixelFormat.Format32bppArgb);
        try
        {
            float x = source.HorizontalResolution, y = source.VerticalResolution;
            if (float.IsFinite(x) && float.IsFinite(y) && x > 0 && y > 0 && x < 65536 && y < 65536) result.SetResolution(x, y);
            using var graphics = Graphics.FromImage(result);
            graphics.CompositingMode = opaque ? CompositingMode.SourceOver : CompositingMode.SourceCopy;
            if (opaque) graphics.Clear(Color.White);
            graphics.CompositingQuality = CompositingQuality.HighQuality;
            graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
            graphics.PixelOffsetMode = PixelOffsetMode.Half;
            using var attributes = new ImageAttributes(); attributes.SetWrapMode(WrapMode.TileFlipXY);
            graphics.DrawImage(source, new Rectangle(0, 0, width, height), 0, 0, source.Width, source.Height, GraphicsUnit.Pixel, attributes);
            return result;
        }
        catch { result.Dispose(); throw; }
    }

    readonly record struct ExportProgress(int Finished, int Saved, int Failed, string Name);
    sealed record ExportResult(int Finished, int Saved, List<string> Errors);

    sealed class ExportDialog : Form
    {
        readonly string[] paths;
        readonly TextBox destination = new() { Dock = DockStyle.Fill, BackColor = Ui.Card, ForeColor = Ui.Text, BorderStyle = BorderStyle.FixedSingle };
        readonly ComboBox format = new() { Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDownList, FlatStyle = FlatStyle.Flat, BackColor = Ui.Card, ForeColor = Ui.Text };
        readonly NumericUpDown quality = Number(90, 1, 100);
        readonly NumericUpDown width = Number(1920, 1, 32768), height = Number(1080, 1, 32768);
        readonly CheckBox resize = new() { Text = "限制最大尺寸（保持比例，仅缩小）", AutoSize = true, Dock = DockStyle.Fill, ForeColor = Ui.Text };
        readonly ProgressBar progress = new() { Dock = DockStyle.Fill, Minimum = 0 };
        readonly Label status = Ui.Label("设置输出位置与格式，然后开始导出。", 9, Ui.Muted);
        readonly TextBox details = new() { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill, BackColor = Ui.Card, ForeColor = Ui.Muted, BorderStyle = BorderStyle.FixedSingle };
        readonly TableLayoutPanel settings;
        readonly Button start, cancel;
        CancellationTokenSource? cancellation;
        bool running, closeWhenFinished;

        public ExportDialog(string[] paths)
        {
            this.paths = paths;
            Text = "星环看图 · 批量转换与缩放";
            ClientSize = new Size(720, 540); MinimumSize = new Size(680, 550);
            StartPosition = FormStartPosition.CenterParent; BackColor = Ui.Bg; ForeColor = Ui.Text; Font = Ui.Font(9);
            ShowInTaskbar = false; MaximizeBox = false; MinimizeBox = false;
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new(20), ColumnCount = 1, RowCount = 7, BackColor = Ui.Bg };
            foreach (int rowHeight in new[] { 35, 64, 173, 26, 38 }) layout.RowStyles.Add(new(SizeType.Absolute, rowHeight));
            layout.RowStyles.Add(new(SizeType.Percent, 100)); layout.RowStyles.Add(new(SizeType.Absolute, 54));
            var title = Ui.Label($"导出所选的 {paths.Length:N0} 张图片", 15, Ui.Text, true); title.Dock = DockStyle.Fill;
            var explanation = Ui.Label("读取磁盘原图创建新图片；当前未保存的编辑不参与，重名自动追加编号。\r\n动画 GIF 仅导出第一帧，多页图片仅导出第一页。\r\nJPEG 和 BMP 的透明区域使用白色。", 9, Ui.Muted);
            explanation.Dock = DockStyle.Fill;
            layout.Controls.Add(title, 0, 0); layout.Controls.Add(explanation, 0, 1);
            settings = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 4, RowCount = 4, BackColor = Ui.Bg };
            settings.ColumnStyles.Add(new(SizeType.Absolute, 72)); settings.ColumnStyles.Add(new(SizeType.Percent, 50));
            settings.ColumnStyles.Add(new(SizeType.Absolute, 88)); settings.ColumnStyles.Add(new(SizeType.Percent, 50));
            foreach (int rowHeight in new[] { 40, 40, 38, 40 }) settings.RowStyles.Add(new(SizeType.Absolute, rowHeight));
            var destinationRow = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, Margin = new(0), BackColor = Ui.Bg };
            destinationRow.ColumnStyles.Add(new(SizeType.Percent, 100)); destinationRow.ColumnStyles.Add(new(SizeType.Absolute, 112));
            var browse = Ui.Button("选择文件夹", Browse); browse.Dock = DockStyle.Fill; browse.Height = 28; browse.Margin = new(8, 0, 0, 4);
            destination.Margin = new(0, 3, 0, 4); destinationRow.Controls.Add(destination, 0, 0); destinationRow.Controls.Add(browse, 1, 0);
            settings.Controls.Add(Field("输出到"), 0, 0); settings.Controls.Add(destinationRow, 1, 0); settings.SetColumnSpan(destinationRow, 3);
            format.Items.AddRange(["PNG（保留透明）", "JPEG（照片）", "BMP（位图）", "TIFF"]); format.SelectedIndex = 0;
            settings.Controls.Add(Field("格式"), 0, 1); settings.Controls.Add(format, 1, 1);
            settings.Controls.Add(Field("JPEG 质量"), 2, 1); settings.Controls.Add(quality, 3, 1);
            settings.Controls.Add(resize, 0, 2); settings.SetColumnSpan(resize, 4);
            settings.Controls.Add(Field("宽度 px"), 0, 3); settings.Controls.Add(width, 1, 3);
            settings.Controls.Add(Field("高度 px"), 2, 3); settings.Controls.Add(height, 3, 3);
            format.SelectedIndexChanged += (_, _) => quality.Enabled = format.SelectedIndex == 1;
            resize.CheckedChanged += (_, _) => width.Enabled = height.Enabled = resize.Checked;
            quality.Enabled = false; width.Enabled = height.Enabled = false;
            layout.Controls.Add(settings, 0, 2); layout.Controls.Add(progress, 0, 3);
            status.Dock = DockStyle.Fill; layout.Controls.Add(status, 0, 4); layout.Controls.Add(details, 0, 5);
            var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, Padding = new(0, 12, 0, 0), WrapContents = false, BackColor = Ui.Bg };
            cancel = Ui.Button("关闭", () => { if (running) RequestCancel(false); else Close(); }); cancel.Width = 96;
            start = Ui.Button("开始导出", StartExport, true); start.Width = 120;
            buttons.Controls.Add(cancel); buttons.Controls.Add(start); layout.Controls.Add(buttons, 0, 6);
            Controls.Add(layout); AcceptButton = start; CancelButton = cancel;
            FormClosing += (_, e) => { if (running) { e.Cancel = true; RequestCancel(true); } };
            FormClosed += (_, _) => cancellation?.Dispose();
        }

        void Browse()
        {
            using var picker = new FolderBrowserDialog { Description = "选择批量导出的目标文件夹", UseDescriptionForTitle = true, ShowNewFolderButton = true };
            if (Directory.Exists(destination.Text)) picker.SelectedPath = destination.Text;
            if (picker.ShowDialog(this) == DialogResult.OK) destination.Text = picker.SelectedPath;
        }

        async void StartExport()
        {
            if (running) return;
            string folder;
            try
            {
                if (string.IsNullOrWhiteSpace(destination.Text)) throw new ArgumentException("请选择输出文件夹。");
                folder = Path.GetFullPath(destination.Text.Trim());
                Directory.CreateDirectory(folder);
            }
            catch (Exception ex) when (IsExportError(ex)) { MessageBox.Show(this, ex.Message, "无法导出", MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }
            string extension = new[] { ".png", ".jpg", ".bmp", ".tif" }[format.SelectedIndex];
            int maxWidth = resize.Checked ? (int)width.Value : 0, maxHeight = resize.Checked ? (int)height.Value : 0, jpegQuality = (int)quality.Value;
            cancellation?.Dispose(); cancellation = new CancellationTokenSource();
            var token = cancellation.Token;
            running = true; closeWhenFinished = false; settings.Enabled = false; start.Enabled = false;
            cancel.Enabled = true; cancel.Text = "取消任务"; details.Clear(); progress.Maximum = paths.Length; progress.Value = 0;
            status.Text = "正在准备导出…";
            var reporter = new Progress<ExportProgress>(item =>
            {
                if (!running || IsDisposed) return;
                progress.Value = Math.Clamp(item.Finished, 0, paths.Length);
                if (!token.IsCancellationRequested) status.Text = $"{item.Finished:N0}/{paths.Length:N0} · 已保存 {item.Saved:N0} · 失败 {item.Failed:N0} · {item.Name}";
            });
            try
            {
                var result = await Task.Run(() => ExportAll(folder, extension, maxWidth, maxHeight, jpegQuality, token, reporter));
                status.Text = $"{(token.IsCancellationRequested ? "已停止" : "导出完成")} · 已保存 {result.Saved:N0} · 失败 {result.Errors.Count:N0} · 未处理 {paths.Length - result.Finished:N0}";
                details.Text = result.Errors.Count > 0 ? string.Join(Environment.NewLine, result.Errors) : "图片已保存到：" + folder;
            }
            catch (Exception ex) { status.Text = "导出中止：" + ex.Message; }
            finally
            {
                running = false; settings.Enabled = true; start.Enabled = true; start.Text = "再次导出"; cancel.Enabled = true; cancel.Text = "关闭";
                if (closeWhenFinished) Close();
            }
        }

        ExportResult ExportAll(string folder, string extension, int maxWidth, int maxHeight, int jpegQuality, CancellationToken token, IProgress<ExportProgress> reporter)
        {
            int finished = 0, saved = 0;
            var errors = new List<string>();
            foreach (string path in paths)
            {
                if (token.IsCancellationRequested) break;
                string name;
                try
                {
                    name = Path.GetFileName(path);
                    reporter.Report(new(finished, saved, errors.Count, name));
                    ExportOne(path, Path.Combine(folder, Path.GetFileNameWithoutExtension(path) + extension), maxWidth, maxHeight, jpegQuality);
                    saved++;
                }
                catch (Exception ex) when (IsExportError(ex)) { errors.Add($"{path}：{ex.Message}"); }
                finished++;
                reporter.Report(new(finished, saved, errors.Count, ""));
            }
            return new(finished, saved, errors);
        }

        void RequestCancel(bool close)
        {
            closeWhenFinished |= close; cancellation?.Cancel(); cancel.Enabled = false;
            status.Text = "正在完成当前图片，随后停止…";
        }

        static NumericUpDown Number(int value, int minimum, int maximum) => new()
        {
            Minimum = minimum, Maximum = maximum, Value = value, ThousandsSeparator = true, Dock = DockStyle.Fill,
            BackColor = Ui.Card, ForeColor = Ui.Text, BorderStyle = BorderStyle.FixedSingle, Margin = new(0, 3, 0, 6)
        };
        static Label Field(string text) { var label = Ui.Label(text, 9, Ui.Muted); label.Dock = DockStyle.Fill; return label; }
    }

    static bool IsExportError(Exception ex) => ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or InvalidOperationException or OutOfMemoryException or ExternalException or System.Security.SecurityException;
}
