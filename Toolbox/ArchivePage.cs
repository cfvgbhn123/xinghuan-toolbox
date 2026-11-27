using System.Diagnostics;

namespace OrbitToolbox;

internal sealed class ArchivePage : UserControl
{
    readonly ArchiveService service = new();
    readonly List<string> sources = [];
    readonly TextBox archivePath = Input("选择或拖入 ZIP / 7Z / RAR / BR 等压缩文件"), destination = Input("解压到文件夹"), outputPath = Input("压缩包保存位置"), password = Input("无密码请留空");
    readonly ComboBox format = Select("ZIP · 通用", "7Z · 高压缩率", "TAR · 仅打包", "BR · 单文件", "TAR.BR · 文件夹 / 多文件");
    readonly ComboBox level = Select("快速", "标准", "最高"), collision = Select("重名自动改名", "跳过已有文件", "覆盖已有文件");
    readonly CheckBox ownFolder = new() { Text = "解压到同名文件夹", Checked = true, AutoSize = true, ForeColor = Ui.Text, Margin = new(0, 8, 16, 0) };
    readonly Label summary = Ui.Label("拖入压缩包即可查看内容；切到“新建压缩包”打包文件。", 9, Ui.Muted), status = Ui.Label("就绪", 9, Ui.Muted);
    readonly ProgressBar progress = new() { Dock = DockStyle.Fill, Height = 6, Style = ProgressBarStyle.Continuous };
    readonly DataGridView grid = new();
    readonly Panel content = new() { Dock = DockStyle.Fill }, options = new() { Dock = DockStyle.Bottom, Height = 148 };
    readonly FlowLayoutPanel actions = new() { Dock = DockStyle.Top, Height = 48, WrapContents = false };
    readonly Button browseMode, createMode, cancel, openOutput;
    readonly System.Windows.Forms.Timer progressTimer = new() { Interval = 100 };
    readonly List<Control> lockWhileBusy = [];
    CancellationTokenSource? operation;
    ArchiveProgress? latest;
    bool creating, disposed;
    string? lastOutput;
    IReadOnlyList<ArchiveItem> entries = [];
    internal bool Busy => operation != null;
    internal bool Creating => creating;
    internal int DisplayedItems => grid.Rows.Count;
    internal int SourceCount => sources.Count;
    internal string StatusText => status.Text;

    static TextBox Input(string placeholder) => new() { PlaceholderText = placeholder, Dock = DockStyle.Fill, BackColor = Ui.Card, ForeColor = Ui.Text, BorderStyle = BorderStyle.FixedSingle, Margin = new(0, 4, 10, 0) };
    static ComboBox Select(params string[] values)
    {
        var box = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, BackColor = Ui.Card, ForeColor = Ui.Text, Width = 170, FlatStyle = FlatStyle.Flat, Margin = new(0, 4, 14, 0) };
        box.Items.AddRange(values); box.SelectedIndex = 0; return box;
    }
    public ArchivePage()
    {
        Dock = DockStyle.Fill; BackColor = Ui.Bg; ForeColor = Ui.Text; Font = Ui.Font(); Padding = new(26, 16, 26, 16);
        var heading = new Panel { Dock = DockStyle.Top, Height = 78 };
        var title = Ui.Label("压缩与解压", 20, Ui.Text, true); title.SetBounds(0, 0, 320, 38);
        var subtitle = Ui.Label("7-Zip  /  ZIP · 7Z · RAR 解压  /  Brotli BR · TAR.BR", 9, Ui.Amber); subtitle.SetBounds(2, 42, 800, 26);
        var integration = Ui.Button("资源管理器入口", ShowIntegration); integration.Width = 150; integration.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        heading.SizeChanged += (_, _) => integration.Location = new(Math.Max(0, heading.Width - integration.Width), 4);
        heading.Controls.Add(title); heading.Controls.Add(subtitle); heading.Controls.Add(integration); lockWhileBusy.Add(integration);
        var modes = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 54, WrapContents = false };
        browseMode = Ui.Button("打开与解压", () => SetMode(false), true); browseMode.Width = 148;
        createMode = Ui.Button("新建压缩包", () => SetMode(true)); createMode.Width = 148;
        modes.Controls.Add(browseMode); modes.Controls.Add(createMode); lockWhileBusy.AddRange([browseMode, createMode]);
        var bottom = new TableLayoutPanel { Dock = DockStyle.Bottom, Height = 74, ColumnCount = 2, RowCount = 2, Padding = new(0, 10, 0, 0) };
        bottom.ColumnStyles.Add(new(SizeType.Percent, 100)); bottom.ColumnStyles.Add(new(SizeType.Absolute, 250)); bottom.RowStyles.Add(new(SizeType.Absolute, 40)); bottom.RowStyles.Add(new(SizeType.Absolute, 12));
        status.Dock = DockStyle.Fill; status.AutoEllipsis = true; bottom.Controls.Add(status, 0, 0); bottom.Controls.Add(progress, 0, 1); bottom.SetColumnSpan(progress, 2);
        var resultButtons = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false };
        cancel = Ui.Button("取消", () => operation?.Cancel()); cancel.Width = 80; cancel.Enabled = false;
        openOutput = Ui.Button("打开结果位置", OpenOutput); openOutput.Width = 150; openOutput.Enabled = false; resultButtons.Controls.Add(openOutput); resultButtons.Controls.Add(cancel); bottom.Controls.Add(resultButtons, 1, 0);
        grid.Dock = DockStyle.Fill; grid.BackgroundColor = Ui.Card; grid.BorderStyle = BorderStyle.None; grid.AllowUserToAddRows = false; grid.AllowUserToDeleteRows = false;
        grid.ReadOnly = true; grid.RowHeadersVisible = false; grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect; grid.MultiSelect = true; grid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
        grid.EnableHeadersVisualStyles = false; grid.ColumnHeadersDefaultCellStyle = new() { BackColor = Ui.Side, ForeColor = Ui.Muted, Font = Ui.Font(9), Padding = new(8) };
        grid.DefaultCellStyle = new() { BackColor = Ui.Card, ForeColor = Ui.Text, SelectionBackColor = Color.FromArgb(39, 61, 79), SelectionForeColor = Ui.Text, Font = Ui.Font(9), Padding = new(6, 2, 6, 2) };
        grid.GridColor = Ui.Border; grid.RowTemplate.Height = 34; grid.ColumnHeadersHeight = 38; grid.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
        summary.Dock = DockStyle.Top; summary.Height = 34; summary.AutoEllipsis = true;
        content.Controls.Add(grid); content.Controls.Add(summary); content.Controls.Add(actions);
        Controls.Add(content); Controls.Add(options); Controls.Add(bottom); Controls.Add(modes); Controls.Add(heading);
        password.UseSystemPasswordChar = true; level.SelectedIndex = 1;
        format.SelectedIndexChanged += (_, _) => { UpdateOutputExtension(); UpdateFormatHint(); };
        progressTimer.Tick += (_, _) => { if (Interlocked.Exchange(ref latest, null) is { } p) ApplyProgress(p); }; progressTimer.Start();
        foreach (Control target in new Control[] { this, grid, summary, content })
        {
            target.AllowDrop = true;
            target.DragEnter += (_, e) => e.Effect = !Busy && e.Data?.GetDataPresent(DataFormats.FileDrop) == true ? DragDropEffects.Copy : DragDropEffects.None;
            target.DragDrop += async (_, e) => { if (e.Data?.GetData(DataFormats.FileDrop) is string[] files) await AcceptPathsAsync(files); };
        }
        SetMode(false);
    }
    void SetMode(bool create)
    {
        if (Busy) return; creating = create;
        browseMode.BackColor = create ? Ui.Card : Ui.Cyan; browseMode.ForeColor = create ? Ui.Text : Ui.Bg;
        createMode.BackColor = create ? Ui.Cyan : Ui.Card; createMode.ForeColor = create ? Ui.Bg : Ui.Text;
        foreach (var control in new Control[] { archivePath, destination, outputPath, password, format, level, collision, ownFolder }) control.Parent?.Controls.Remove(control);
        foreach (Control control in actions.Controls.Cast<Control>().ToArray()) control.Dispose();
        foreach (Control control in options.Controls.Cast<Control>().ToArray()) control.Dispose();
        void Action(string text, Action action, int width = 120, bool primary = false) { var b = Ui.Button(text, action, primary); b.Width = width; actions.Controls.Add(b); }
        if (create)
        {
            Action("添加文件", AddFiles); Action("添加文件夹", AddFolder); Action("移除所选", RemoveSources); Action("清空", () => { sources.Clear(); RenderSources(); });
            Action("开始压缩", async () => await CreateAsync(), 136, true);
            var layout = OptionsTable();
            AddPathRow(layout, 0, "保存到", outputPath, ChooseOutput);
            var row = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false }; format.Width = 245; row.Controls.Add(format); row.Controls.Add(level);
            layout.Controls.Add(Ui.Label("格式 / 级别", 9, Ui.Muted), 0, 1); layout.Controls.Add(row, 1, 1); layout.SetColumnSpan(row, 2);
            AddPasswordRow(layout, 2); options.Controls.Add(layout); RenderSources(); UpdateFormatHint();
        }
        else
        {
            Action("打开压缩包", async () => await ChooseArchive(), 140); Action("重新读取", async () => await ReadAsync());
            Action("检查完整性", async () => await VerifyAsync(), 140); Action("开始解压", async () => await ExtractAsync(), 136, true);
            var layout = OptionsTable(); AddPathRow(layout, 0, "压缩文件", archivePath, async () => await ChooseArchive());
            AddPathRow(layout, 1, "解压到", destination, ChooseDestination); AddPasswordRow(layout, 2); options.Controls.Add(layout);
            var flags = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 40, WrapContents = false }; flags.Controls.Add(ownFolder); flags.Controls.Add(collision); options.Controls.Add(flags);
            options.Height = 184; RenderEntries();
        }
        if (create) options.Height = 148;
    }
    static TableLayoutPanel OptionsTable()
    {
        var table = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 3, Padding = new(0, 10, 0, 0) };
        table.ColumnStyles.Add(new(SizeType.Absolute, 100)); table.ColumnStyles.Add(new(SizeType.Percent, 100)); table.ColumnStyles.Add(new(SizeType.Absolute, 100));
        for (int i = 0; i < 3; i++) table.RowStyles.Add(new(SizeType.Percent, 33.33f)); return table;
    }
    static void AddPathRow(TableLayoutPanel layout, int row, string label, TextBox text, Action browse)
    {
        var name = Ui.Label(label, 9, Ui.Muted); name.Dock = DockStyle.Fill; layout.Controls.Add(name, 0, row); layout.Controls.Add(text, 1, row);
        var button = Ui.Button("浏览…", browse); button.Dock = DockStyle.Fill; button.Height = 30; button.Margin = new(0, 2, 0, 4); layout.Controls.Add(button, 2, row);
    }
    void AddPasswordRow(TableLayoutPanel table, int row)
    {
        password.Enabled = true; password.UseSystemPasswordChar = true;
        var text = Ui.Label("密码", 9, Ui.Muted); text.Dock = DockStyle.Fill; table.Controls.Add(text, 0, row);
        table.Controls.Add(password, 1, row); var show = new CheckBox { Text = "显示密码", AutoSize = true, ForeColor = Ui.Muted, Margin = new(0, 5, 0, 0) };
        show.CheckedChanged += (_, _) => password.UseSystemPasswordChar = !show.Checked; table.Controls.Add(show, 2, row);
    }
    void Columns(params (string Name, int Weight)[] columns)
    {
        grid.Columns.Clear(); foreach (var (name, weight) in columns) grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = name, FillWeight = weight, SortMode = DataGridViewColumnSortMode.NotSortable });
    }
    static string SizeText(long size) => size >= 1024 * 1024 * 1024 ? $"{size / (1024d * 1024 * 1024):0.##} GB" : size >= 1024 * 1024 ? $"{size / (1024d * 1024):0.##} MB" : size >= 1024 ? $"{size / 1024d:0.##} KB" : size + " B";
    void RenderEntries()
    {
        Columns(("压缩包内路径", 65), ("原始大小", 15), ("类型", 12), ("加密", 8));
        foreach (var item in entries) grid.Rows.Add(item.Name, item.IsDirectory ? "—" : SizeText(item.Size), item.IsDirectory ? "文件夹" : "文件", item.Encrypted ? "是" : "—");
        summary.Text = entries.Count == 0 ? "拖入压缩包或点击“打开压缩包”。支持 RAR 解压、BR 与 TAR.BR。" : $"{entries.Count} 个条目  ·  文件合计 {SizeText(entries.Where(e => !e.IsDirectory).Sum(e => e.Size))}  ·  {Path.GetFileName(archivePath.Text)}";
    }
    void RenderSources()
    {
        Columns(("名称", 25), ("类型", 12), ("来源位置", 63));
        foreach (string source in sources) { int index = grid.Rows.Add(Path.GetFileName(source), Directory.Exists(source) ? "文件夹" : "文件", source); grid.Rows[index].Tag = source; }
        UpdateFormatHint();
    }
    void UpdateFormatHint()
    {
        if (!creating) return;
        summary.Text = $"已添加 {sources.Count} 项  ·  " + ((ArchiveFormat)format.SelectedIndex switch
        {
            ArchiveFormat.Brotli => "BR 压缩单个文件；多个文件 / 文件夹请选择 TAR.BR。",
            ArchiveFormat.TarBrotli => "先打包目录再用 Brotli 压缩，支持多个文件和空文件夹。",
            ArchiveFormat.Tar => "TAR 保留目录结构，仅打包，不压缩、不加密。",
            ArchiveFormat.Zip => "ZIP 通用格式；加密密码使用英文 / 数字 / ASCII 符号，中文密码请选择 7Z。",
            _ => "支持文件、文件夹和中文密码加密；原始文件保留。"
        });
        bool encrypted = format.SelectedIndex <= 1; password.Enabled = !Busy && encrypted; if (!encrypted) password.Clear();
    }
    void UpdateOutputExtension()
    {
        if (string.IsNullOrWhiteSpace(outputPath.Text)) return;
        string value = outputPath.Text;
        foreach (var ext in new[] { ".tar.br", ".zip", ".7z", ".tar", ".br" }) if (value.EndsWith(ext, StringComparison.OrdinalIgnoreCase)) { value = value[..^ext.Length]; break; }
        outputPath.Text = value + ArchiveService.Extension((ArchiveFormat)format.SelectedIndex);
    }
    void AddFiles()
    {
        using var dialog = new OpenFileDialog { Title = "添加要压缩的文件", Multiselect = true, Filter = "所有文件|*.*" };
        if (dialog.ShowDialog(this) == DialogResult.OK) AddSources(dialog.FileNames);
    }
    void AddFolder()
    {
        using var dialog = new FolderBrowserDialog { Description = "选择要压缩的文件夹", UseDescriptionForTitle = true };
        if (dialog.ShowDialog(this) == DialogResult.OK) AddSources([dialog.SelectedPath]);
    }
    void RemoveSources()
    {
        foreach (string source in grid.SelectedRows.Cast<DataGridViewRow>().Select(r => r.Tag as string).OfType<string>().ToArray()) sources.Remove(source); RenderSources();
    }
    internal void AddSources(IEnumerable<string> paths)
    {
        if (Busy) return; SetMode(true);
        foreach (string p in paths)
        {
            string file = Path.TrimEndingDirectorySeparator(Path.GetFullPath(p));
            if (Path.GetFileName(file).Length == 0) { status.Text = "请选择具体文件或文件夹，不支持直接打包整个磁盘根目录。"; continue; }
            if ((File.Exists(file) || Directory.Exists(file)) && !sources.Contains(file, StringComparer.OrdinalIgnoreCase)) sources.Add(file);
        }
        if (outputPath.Text.Length == 0 && sources.Count > 0)
            outputPath.Text = Path.Combine(Path.GetDirectoryName(sources[0])!, Path.GetFileNameWithoutExtension(sources[0]) + ArchiveService.Extension((ArchiveFormat)format.SelectedIndex));
        RenderSources();
    }
    internal async Task AcceptPathsAsync(string[] paths, bool forceCreate = false)
    {
        if (Busy) { status.Text = "当前任务正在进行，请完成或取消后再打开文件。"; return; }
        bool archive = paths.Length == 1 && File.Exists(paths[0]) && new[] { ".zip", ".7z", ".rar", ".br", ".tar", ".gz", ".bz2", ".xz", ".zst", ".tgz", ".tbz2", ".txz", ".iso", ".cab", ".001" }.Contains(Path.GetExtension(paths[0]), StringComparer.OrdinalIgnoreCase);
        if (!forceCreate && !creating && archive) await OpenAsync(paths[0]); else AddSources(paths);
    }
    async Task ChooseArchive()
    {
        using var dialog = new OpenFileDialog { Title = "打开压缩包", Filter = "压缩文件|*.zip;*.7z;*.rar;*.br;*.tar;*.gz;*.bz2;*.xz;*.zst;*.tgz;*.tbz2;*.txz;*.iso;*.cab;*.001|所有文件|*.*" };
        if (dialog.ShowDialog(this) == DialogResult.OK) await OpenAsync(dialog.FileName);
    }
    internal async Task OpenAsync(string file)
    {
        if (Busy) return; SetMode(false); archivePath.Text = Path.GetFullPath(file); password.Clear(); entries = []; RenderEntries();
        destination.Text = Path.GetDirectoryName(archivePath.Text); await ReadAsync();
    }
    void ChooseDestination()
    {
        using var dialog = new FolderBrowserDialog { Description = "选择解压位置", UseDescriptionForTitle = true, SelectedPath = destination.Text };
        if (dialog.ShowDialog(this) == DialogResult.OK) destination.Text = dialog.SelectedPath;
    }
    void ChooseOutput()
    {
        using var dialog = new SaveFileDialog { Title = "保存新压缩包", Filter = "压缩文件|*" + ArchiveService.Extension((ArchiveFormat)format.SelectedIndex), FileName = outputPath.Text, DefaultExt = ArchiveService.Extension((ArchiveFormat)format.SelectedIndex).TrimStart('.'), AddExtension = true };
        if (dialog.ShowDialog(this) == DialogResult.OK) outputPath.Text = dialog.FileName;
    }
    async Task ReadAsync() => await Work("正在读取压缩包…", async (token, sink) =>
    {
        entries = []; RenderEntries();
        string file = archivePath.Text, pass = password.Text;
        var result = await Task.Run(() => service.ListAsync(file, pass, token, sink), token);
        entries = result; RenderEntries(); status.Text = $"已读取 {result.Count} 个条目。";
    });
    async Task VerifyAsync() => await Work("正在检查完整性…", async (token, sink) =>
    {
        string file = archivePath.Text, pass = password.Text;
        await Task.Run(() => service.TestAsync(file, pass, token, sink), token);
        status.Text = file.EndsWith(".br", StringComparison.OrdinalIgnoreCase) ? "Brotli 数据流完整，可解码。BR 不自带校验和。" : "完整性检查通过。";
    });
    internal async Task ExtractAsync() => await Work("正在解压…", async (token, sink) =>
    {
        if (string.IsNullOrWhiteSpace(destination.Text)) throw new IOException("请先选择解压位置。");
        string file = archivePath.Text, dest = destination.Text, pass = password.Text; bool own = ownFolder.Checked; var mode = (ArchiveCollision)collision.SelectedIndex;
        var result = await Task.Run(() => service.ExtractAsync(file, dest, pass, mode, own, token, sink), token);
        lastOutput = result.Output; status.Text = $"解压完成：{result.Files} 个文件" + (result.Skipped > 0 ? $"，跳过 {result.Skipped} 个已有文件" : "") + "。";
    });
    internal async Task CreateAsync() => await Work("正在压缩…", async (token, sink) =>
    {
        if (string.IsNullOrWhiteSpace(outputPath.Text)) throw new IOException("请选择压缩包保存位置。");
        string[] files = sources.ToArray(); string output = outputPath.Text, pass = password.Text; var type = (ArchiveFormat)format.SelectedIndex; int quality = new[] { 1, 5, 9 }[level.SelectedIndex];
        var result = await Task.Run(() => service.CompressAsync(files, output, type, pass, quality, token, sink), token);
        lastOutput = result.Output; status.Text = "压缩完成：" + Path.GetFileName(result.Output) + "  ·  " + SizeText(new FileInfo(result.Output).Length);
    });
    sealed class Sink(Action<ArchiveProgress> report) : IProgress<ArchiveProgress> { public void Report(ArchiveProgress value) => report(value); }
    async Task Work(string message, Func<CancellationToken, IProgress<ArchiveProgress>, Task> action)
    {
        if (Busy || disposed) return; using var cts = new CancellationTokenSource(); operation = cts; SetBusy(true); status.Text = message;
        try
        {
            await action(cts.Token, new Sink(p => Interlocked.Exchange(ref latest, p)));
            Interlocked.Exchange(ref latest, null); if (!disposed) { progress.Style = ProgressBarStyle.Continuous; progress.Value = 100; }
        }
        catch (OperationCanceledException) { if (!disposed) status.Text = "任务已取消；此前已保存的文件会保留，原始文件不会删除。"; }
        catch (Exception ex) { if (!disposed) { status.Text = "操作失败：" + ex.Message.Replace('\n', ' ').Replace('\r', ' '); summary.Text = ex.Message; progress.Value = 0; } }
        finally { operation = null; Interlocked.Exchange(ref latest, null); if (!disposed) SetBusy(false); }
    }
    void SetBusy(bool value)
    {
        foreach (var control in lockWhileBusy) control.Enabled = !value;
        actions.Enabled = options.Enabled = !value; cancel.Enabled = value; openOutput.Enabled = !value && lastOutput != null;
        if (value) { progress.Style = ProgressBarStyle.Marquee; progress.Value = 0; }
        else { progress.Style = ProgressBarStyle.Continuous; if (creating) UpdateFormatHint(); }
    }
    void ApplyProgress(ArchiveProgress value)
    {
        status.Text = value.Message;
        if (value.Percent is { } percent) { progress.Style = ProgressBarStyle.Continuous; progress.Value = Math.Clamp(percent, 0, 100); }
        else progress.Style = ProgressBarStyle.Marquee;
    }
    void OpenOutput()
    {
        if (lastOutput == null) return;
        try { var info = new ProcessStartInfo("explorer.exe") { UseShellExecute = true }; if (File.Exists(lastOutput)) { info.ArgumentList.Add("/select,"); info.ArgumentList.Add(lastOutput); } else info.ArgumentList.Add(lastOutput); Process.Start(info); }
        catch (Exception ex) { status.Text = "打开结果位置失败：" + ex.Message; }
    }
    void ShowIntegration()
    {
        using var dialog = new Form { Text = "资源管理器入口", ClientSize = new(590, 260), BackColor = Ui.Bg, ForeColor = Ui.Text, Font = Ui.Font(), StartPosition = FormStartPosition.CenterParent, FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false };
        var info = Ui.Label("添加当前用户的右键菜单和“打开方式”入口。\n启用后，可右键文件 / 文件夹交给星环压缩；压缩包可在“打开方式”中选择星环。\n默认压缩软件请在 Windows 默认应用中自行选择。", 10, Ui.Muted); info.SetBounds(24, 18, 540, 125); dialog.Controls.Add(info);
        var buttons = new FlowLayoutPanel { Location = new(24, 165), Size = new(540, 60), WrapContents = false };
        void Apply(bool enabled)
        {
            try { ArchiveIntegration.SetEnabled(enabled); status.Text = enabled ? "已添加当前用户的资源管理器入口。" : "已移除星环压缩的资源管理器入口。"; dialog.Close(); }
            catch (Exception ex) { info.Text = ex.Message; }
        }
        buttons.Controls.Add(Ui.Button("启用入口", () => Apply(true), true)); buttons.Controls.Add(Ui.Button("移除入口", () => Apply(false))); buttons.Controls.Add(Ui.Button("默认应用", () => Process.Start(new ProcessStartInfo("ms-settings:defaultapps") { UseShellExecute = true }))); dialog.Controls.Add(buttons); dialog.ShowDialog(this);
    }
    protected override void Dispose(bool disposing)
    {
        if (disposing && !disposed) { disposed = true; operation?.Cancel(); progressTimer.Stop(); progressTimer.Dispose(); password.Clear(); }
        base.Dispose(disposing);
    }
}
