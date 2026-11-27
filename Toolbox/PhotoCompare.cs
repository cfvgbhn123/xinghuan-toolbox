namespace OrbitToolbox;

internal static class PhotoCompare
{
    public static void Show(IWin32Window owner, string[] paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        if (paths.Length < 2)
        {
            MessageBox.Show(owner, "请按住 Ctrl 选择至少两张图片，再打开对比。", "图片对比", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        using var dialog = new CompareDialog(paths.Take(2).ToArray());
        dialog.ShowDialog(owner);
    }

    sealed class CompareDialog : Form
    {
        readonly string[] paths;
        readonly PhotoCanvas[] canvases = [new(), new()];
        readonly Label[] names = [Ui.Label("", 10, Ui.Text, true), Ui.Label("", 10, Ui.Text, true)];
        readonly Label[] details = [Ui.Label("正在读取图片…", 9, Ui.Muted), Ui.Label("正在读取图片…", 9, Ui.Muted)];
        readonly Label[] scales = [Ui.Label("", 9, Ui.Cyan), Ui.Label("", 9, Ui.Cyan)];
        readonly ToolTip tooltips = new();
        int generation;
        bool closed;

        public CompareDialog(string[] paths)
        {
            this.paths = paths;
            Text = "星环看图 · 双图对比"; StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size(1180, 760); MinimumSize = new Size(720, 480);
            BackColor = Ui.Bg; ForeColor = Ui.Text; Font = Ui.Font(9); KeyPreview = true;
            ShowInTaskbar = false; MinimizeBox = false;

            var toolbar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 52, Padding = new(12, 8, 4, 6), WrapContents = false, BackColor = Ui.Side };
            void Button(string text, Action action, int width)
            {
                var button = Ui.Button(text, action); button.Width = width; toolbar.Controls.Add(button);
            }
            Button("同时适应", () => Both(c => c.Fit()), 100); Button("同时 100%", () => Both(c => c.Actual()), 104);
            Button("− 缩小", () => Both(c => c.ZoomOut()), 84); Button("+ 放大", () => Both(c => c.ZoomIn()), 84);
            var instruction = Ui.Label("滚轮独立缩放 · 拖动独立平移 · Esc 关闭", 9, Ui.Muted); instruction.Width = 320; instruction.Height = 36; toolbar.Controls.Add(instruction);
            var columns = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, BackColor = Ui.Border, Padding = new(0, 1, 0, 0) };
            columns.ColumnStyles.Add(new(SizeType.Percent, 50)); columns.ColumnStyles.Add(new(SizeType.Percent, 50)); columns.RowStyles.Add(new(SizeType.Percent, 100));
            for (int i = 0; i < 2; i++)
            {
                int side = i;
                var panel = new Panel { Dock = DockStyle.Fill, BackColor = Ui.Bg, Margin = new(i == 0 ? 0 : 1, 0, i == 0 ? 1 : 0, 0) };
                names[i].Text = Path.GetFileName(paths[i]); names[i].Dock = DockStyle.Top; names[i].Height = 42; names[i].Padding = new(14, 0, 12, 0); names[i].BackColor = Ui.Side; names[i].AutoEllipsis = true;
                tooltips.SetToolTip(names[i], paths[i]);
                details[i].Dock = DockStyle.Bottom; details[i].Height = 58; details[i].Padding = new(14, 4, 12, 4); details[i].BackColor = Ui.Side; details[i].AutoEllipsis = true;
                scales[i].Dock = DockStyle.Bottom; scales[i].Height = 25; scales[i].Padding = new(14, 0, 12, 0); scales[i].BackColor = Ui.Side;
                canvases[i].Dock = DockStyle.Fill; canvases[i].BackColor = Color.FromArgb(18, 23, 32);
                canvases[i].ViewChanged += (_, _) => { if (!closed) scales[side].Text = canvases[side].CurrentImage == null ? "" : $"缩放 {canvases[side].ZoomPercent:0.#}%"; };
                panel.Controls.Add(canvases[i]); panel.Controls.Add(scales[i]); panel.Controls.Add(details[i]); panel.Controls.Add(names[i]); columns.Controls.Add(panel, i, 0);
            }
            Controls.Add(columns); Controls.Add(toolbar);
            Shown += (_, _) => { int request = ++generation; _ = LoadBothAsync(request); };
            FormClosed += (_, _) => { closed = true; ++generation; };
            KeyDown += (_, e) =>
            {
                switch (e.KeyCode)
                {
                    case Keys.Escape: Close(); break;
                    case Keys.D0: case Keys.NumPad0: case Keys.F: Both(c => c.Fit()); break;
                    case Keys.D1: case Keys.NumPad1: Both(c => c.Actual()); break;
                    case Keys.Add: case Keys.Oemplus: Both(c => c.ZoomIn()); break;
                    case Keys.Subtract: case Keys.OemMinus: Both(c => c.ZoomOut()); break;
                    default: return;
                }
                e.Handled = true; e.SuppressKeyPress = true;
            };
        }

        void Both(Action<PhotoCanvas> action)
        {
            foreach (var canvas in canvases) if (canvas.CurrentImage != null) action(canvas);
        }

        async Task LoadBothAsync(int request)
        {
            // Decode sequentially to avoid two large decoder working sets at the same time.
            await LoadPaneAsync(0, request);
            if (!closed && !IsDisposed && request == generation) await LoadPaneAsync(1, request);
        }

        async Task LoadPaneAsync(int side, int request)
        {
            Bitmap? bitmap = null;
            try
            {
                // Capture no controls in the decoder: closing the dialog may dispose them while this runs.
                string path = paths[side];
                var loaded = await Task.Run(() =>
                {
                    var decoded = PhotoImaging.Load(path);
                    try
                    {
                        var info = new FileInfo(path);
                        return (Image: decoded, Length: info.Length, Modified: info.LastWriteTime);
                    }
                    catch { decoded.Dispose(); throw; }
                });
                bitmap = loaded.Image;
                if (closed || IsDisposed || request != generation) return;
                string format = Path.GetExtension(path).TrimStart('.').ToUpperInvariant();
                details[side].Text = $"{bitmap.Width:N0} × {bitmap.Height:N0} 像素 · {format} · {loaded.Length / 1024d / 1024d:0.##} MB\n修改：{loaded.Modified:yyyy-MM-dd HH:mm:ss}";
                canvases[side].SetImage(bitmap); bitmap = null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or OutOfMemoryException or NotSupportedException or System.Runtime.InteropServices.ExternalException)
            {
                if (!closed && !IsDisposed && request == generation)
                {
                    details[side].ForeColor = Ui.Pink; details[side].Text = "无法加载图片：" + ex.Message; tooltips.SetToolTip(details[side], ex.Message);
                }
            }
            finally { bitmap?.Dispose(); }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { closed = true; ++generation; tooltips.Dispose(); }
            base.Dispose(disposing);
        }
    }
}
