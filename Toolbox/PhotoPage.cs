using System.Diagnostics;
using System.Drawing.Imaging;
using System.Drawing.Printing;
using Microsoft.VisualBasic.FileIO;

namespace OrbitToolbox;

// The page owns navigation and selections. Image decoding runs outside the UI thread;
// request versions ensure a late decode cannot replace a newer selection.
internal sealed class PhotoPage : UserControl
{
    readonly PhotoLibrary library;
    readonly TreeView folders = new() { Dock = DockStyle.Fill, HideSelection = false, BorderStyle = BorderStyle.None, BackColor = Ui.Side, ForeColor = Ui.Text, ShowLines = false, ItemHeight = 27 };
    readonly PhotoThumbnailList gallery = new() { Dock = DockStyle.Fill, View = View.LargeIcon, MultiSelect = true, HideSelection = false, BorderStyle = BorderStyle.None, BackColor = Ui.Bg, ForeColor = Ui.Text, ShowItemToolTips = true };
    readonly PhotoThumbnailList filmstrip = new() { Dock = DockStyle.Bottom, Height = 142, View = View.LargeIcon, MultiSelect = false, HideSelection = false, BorderStyle = BorderStyle.None, BackColor = Ui.Side, ForeColor = Ui.Text, Visible = false };
    readonly ImageList thumbs = new() { ImageSize = new(144, 108), ColorDepth = ColorDepth.Depth32Bit };
    readonly PhotoCanvas canvas = new() { Dock = DockStyle.Fill };
    readonly TextBox properties = new() { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, BorderStyle = BorderStyle.None, BackColor = Ui.Side, ForeColor = Ui.Muted };
    readonly Panel propertyPanel = new() { Dock = DockStyle.Bottom, Height = 168, Padding = new(12, 6, 8, 8), BackColor = Ui.Side };
    readonly Label imageTitle = Ui.Label("选择图片开始预览", 11, Ui.Text, true);
    readonly Label status = Ui.Label("打开文件夹，或将图片拖入这里", 9, Ui.Muted);
    readonly TextBox address = new() { Dock = DockStyle.Fill, BackColor = Ui.Card, ForeColor = Ui.Text, BorderStyle = BorderStyle.FixedSingle };
    readonly TextBox filter = new() { Dock = DockStyle.Fill, PlaceholderText = "搜索文件名…  Ctrl+F", BackColor = Ui.Card, ForeColor = Ui.Text, BorderStyle = BorderStyle.FixedSingle };
    readonly ToolStrip commandBar = Bar(42), browseBar = Bar(36), imageBar = Bar(36);
    readonly ToolStripButton manageButton = new("管理"), viewButton = new("查看"), slideButton = new("播放"), animationButton = new("GIF 暂停"), descendingButton = new("降序"), tagFilterButton = new("仅标记"), propertyButton = new("信息");
    readonly ToolStripComboBox sort = new() { DropDownStyle = ComboBoxStyle.DropDownList, AutoSize = false, Width = 92 };
    readonly ToolStripComboBox ratingFilter = new() { DropDownStyle = ComboBoxStyle.DropDownList, AutoSize = false, Width = 128 };
    readonly ToolStripComboBox interval = new() { DropDownStyle = ComboBoxStyle.DropDownList, AutoSize = false, Width = 80 };
    readonly ToolStripLabel zoomLabel = new("100%"), countLabel = new("0 张"), frameLabel = new("");
    readonly SplitContainer outer = new() { Dock = DockStyle.Fill, FixedPanel = FixedPanel.Panel1, SplitterWidth = 5, BackColor = Ui.Border };
    readonly SplitContainer inner = new() { Dock = DockStyle.Fill, FixedPanel = FixedPanel.Panel2, SplitterWidth = 5, BackColor = Ui.Border };
    readonly System.Windows.Forms.Timer slide = new() { Interval = 3000 }, thumbTimer = new() { Interval = 300 }, filterTimer = new() { Interval = 220 };
    readonly System.Windows.Forms.Timer animationTimer = new() { Interval = 100 };
    readonly SemaphoreSlim previewGate = new(1, 1);
    readonly List<PhotoFileEntry> files = [];
    readonly List<string> history = [];
    readonly Dictionary<string, ListViewItem> items = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, int> thumbIndices = new(StringComparer.OrdinalIgnoreCase);
    readonly Queue<string> thumbOrder = new();
    readonly Queue<string> thumbQueue = new();
    readonly HashSet<string> thumbPending = new(StringComparer.OrdinalIgnoreCase);
    CancellationTokenSource? folderCancel, thumbnailCancel;
    ContextMenuStrip? contextMenu;
    PhotoCanvas? fullCanvas;
    Image? fullSource;
    Form? fullWindow;
    Label? fullCaption;
    string? currentFolder, selectedPath;
    string? startupImage;
    PhotoMetadata? metadata;
    PhotoAnimation? animation;
    int historyIndex = -1, imageRequest, frameIndex, folderVersion, thumbnailVersion;
    int animationLoop;
    bool loadingTree, suppressSelection, ready, viewing, disposed, loadingImage, populating, thumbWorker, folderLoading, fileOperationBusy, replacingAnimationFrame, animationPlaying;
    bool showProperties = true;
    bool restoringFilters;
    string appliedFilter = "";
    int appliedRating;
    bool appliedTag;

    public PhotoPage(string? dataFolder = null)
    {
        library = new PhotoLibrary(dataFolder ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OrbitToolbox", "photos"));
        int savedThumb = Math.Clamp(library.ThumbnailSize, 112, 192); thumbs.ImageSize = new(savedThumb, savedThumb * 3 / 4); filmstrip.Height = savedThumb * 3 / 4 + 36;
        Dock = DockStyle.Fill; BackColor = Ui.Bg; ForeColor = Ui.Text; Font = Ui.Font(9); AllowDrop = true;
        BuildCommands(); BuildLayout(); BuildContextMenu();
        gallery.LargeImageList = thumbs; filmstrip.LargeImageList = thumbs;
        gallery.BadgeText = item => (library.IsTagged((string)item.Tag!) ? "◆ " : "") + Stars((string)item.Tag!);
        gallery.Columns.Add("名称", 240); gallery.Columns.Add("格式", 66); gallery.Columns.Add("大小", 90); gallery.Columns.Add("修改时间", 145); gallery.Columns.Add("评分", 80);
        gallery.SelectedIndexChanged += (_, _) => SelectionChanged();
        gallery.ItemActivate += (_, _) => SetMode(true);
        gallery.ColumnClick += (_, e) => { int next = e.Column switch { 2 => 2, 3 => 1, 4 => 3, _ => 0 }; if (sort.SelectedIndex == next) descendingButton.Checked = !descendingButton.Checked; else sort.SelectedIndex = next; Populate(); };
        filmstrip.SelectedIndexChanged += (_, _) => { if (!suppressSelection && filmstrip.SelectedItems.Count > 0) SelectPath((string)filmstrip.SelectedItems[0].Tag!); };
        folders.BeforeExpand += (_, e) => { if (e.Node != null) LoadChildren(e.Node); };
        folders.AfterSelect += (_, e) => { if (!loadingTree && e.Node?.Tag is string path) _ = OpenFolderAsync(path); };
        address.KeyDown += (_, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; string path = address.Text.Trim().Trim('"'); if (File.Exists(path)) OpenImage(path); else _ = OpenFolderAsync(path); } };
        filter.TextChanged += (_, _) => { if (restoringFilters) return; filterTimer.Stop(); filterTimer.Start(); };
        filterTimer.Tick += (_, _) => { filterTimer.Stop(); Populate(); };
        sort.SelectedIndexChanged += (_, _) => Populate(); ratingFilter.SelectedIndexChanged += (_, _) => Populate();
        descendingButton.CheckedChanged += (_, _) => Populate(); tagFilterButton.CheckedChanged += (_, _) => Populate();
        slide.Tick += (_, _) => { if (!loadingImage) Next(1); };
        animationTimer.Tick += async (_, _) => await AdvanceAnimationAsync();
        thumbTimer.Tick += (_, _) => QueueVisibleThumbnails();
        canvas.ViewChanged += (_, _) => { if (canvas.IsModified) { if (slide.Enabled) StopSlide(); PauseAnimation(); } UpdateImageStatus(); SyncFullImage(); };
        canvas.DoubleClick += (_, _) => ToggleFullScreen();
        DragEnter += (_, e) => { if (e.Data?.GetDataPresent(DataFormats.FileDrop) == true) e.Effect = DragDropEffects.Copy; };
        DragDrop += (_, e) => { if (e.Data?.GetData(DataFormats.FileDrop) is string[] paths && paths.Length > 0) { if (Directory.Exists(paths[0])) _ = OpenFolderAsync(paths[0]); else OpenImage(paths[0]); } };
        VisibleChanged += (_, _) => { if (!Visible) { StopSlide(); PauseAnimation(); } };
        Load += (_, _) =>
        {
            if (ready) return; ready = true; PopulateRoots(); thumbTimer.Start();
            BeginInvoke(() => { if (disposed) return; LayoutPanes(); if (startupImage != null) { string path = startupImage; startupImage = null; OpenImage(path); } else if (folderVersion == 0) _ = OpenFolderAsync(Directory.Exists(library.LastFolder) ? library.LastFolder : Environment.GetFolderPath(Environment.SpecialFolder.MyPictures)); });
        };
        Resize += (_, _) => { if (ready && !viewing) LayoutPanes(false); };
    }

    static ToolStrip Bar(int height) => new() { GripStyle = ToolStripGripStyle.Hidden, Dock = DockStyle.Top, Height = height, AutoSize = false, Padding = new(8, 3, 6, 3), BackColor = Ui.Side, ForeColor = Ui.Text, Renderer = new PhotoStripRenderer(), Font = Ui.Font(9) };
    ToolStripButton Button(ToolStrip strip, string text, Action action, string? tip = null)
    {
        var button = new ToolStripButton(text) { ToolTipText = tip ?? text, Margin = new(2, 0, 2, 0), ForeColor = Ui.Text, AutoToolTip = false };
        button.Click += (_, _) => Guard(action); strip.Items.Add(button); return button;
    }
    void Menu(ToolStripDropDownItem parent, string text, Action action, string? shortcut = null)
    {
        var item = new ToolStripMenuItem(text) { ForeColor = Ui.Text, BackColor = Ui.Side, ShortcutKeyDisplayString = shortcut ?? "" };
        item.Click += (_, _) => Guard(action); parent.DropDownItems.Add(item);
    }
    void BuildCommands()
    {
        var brand = new ToolStripLabel("星环看图") { Font = Ui.Font(12, FontStyle.Bold), ForeColor = Ui.Cyan, Margin = new(5, 0, 16, 0) }; commandBar.Items.Add(brand);
        manageButton.Checked = true; manageButton.Click += (_, _) => SetMode(false); viewButton.Click += (_, _) => SetMode(true);
        commandBar.Items.Add(manageButton); commandBar.Items.Add(viewButton); commandBar.Items.Add(new ToolStripSeparator());
        var file = new ToolStripDropDownButton("文件"); commandBar.Items.Add(file);
        Menu(file, "打开图片…", PickImage, "Ctrl+O"); Menu(file, "打开文件夹…", PickFolder, "Ctrl+Shift+O");
        file.DropDownItems.Add(new ToolStripSeparator()); Menu(file, "另存图片…", () => SaveAs(), "Ctrl+Shift+S"); Menu(file, "打印…", PrintImage, "Ctrl+P");
        Menu(file, "在资源管理器中显示", Reveal, "Ctrl+Enter"); Menu(file, "设置默认看图工具", SetDefault);
        var organize = new ToolStripDropDownButton("整理"); commandBar.Items.Add(organize);
        Menu(organize, "重命名 / 批量重命名…", RenameSelection, "F2"); Menu(organize, "复制到文件夹…", () => TransferSelection(false)); Menu(organize, "移动到文件夹…", () => TransferSelection(true));
        Menu(organize, "复制文件", CopyFiles, "Ctrl+C"); Menu(organize, "复制文件路径", CopyPaths, "Ctrl+Shift+C"); Menu(organize, "移到回收站…", DeleteSelection, "Delete");
        Menu(organize, "并排比较两张图片…", CompareSelection, "Ctrl+M");
        Menu(organize, "批量转换格式 / 缩放导出…", BatchExport);
        var edit = new ToolStripDropDownButton("编辑"); commandBar.Items.Add(edit);
        Menu(edit, "裁剪…", () => EditImage("crop")); Menu(edit, "调整尺寸…", () => EditImage("resize")); Menu(edit, "亮度 / 对比度 / 饱和度…", () => EditImage("adjust"));
        Menu(edit, "水平翻转", () => canvas.Flip(true)); Menu(edit, "垂直翻转", () => canvas.Flip(false)); Menu(edit, "撤销", () => canvas.Undo(), "Ctrl+Z"); Menu(edit, "恢复原图", () => canvas.Reset());
        var rating = new ToolStripDropDownButton("评分 / 标记"); commandBar.Items.Add(rating);
        for (int n = 0; n <= 5; n++) { int value = n; Menu(rating, n == 0 ? "清除评分" : new string('★', n), () => Rate(value), "Ctrl+" + n); }
        Menu(rating, "标记 / 取消标记", ToggleTag, "T");
        Button(commandBar, "快捷键", ShowHelp);
        var modes = new ToolStripDropDownButton("布局") { Alignment = ToolStripItemAlignment.Right }; commandBar.Items.Add(modes);
        Menu(modes, "缩略图", () => SetListView(View.LargeIcon)); Menu(modes, "详细信息", () => SetListView(View.Details)); Menu(modes, "小缩略图", () => ChangeThumbSize(112)); Menu(modes, "标准缩略图", () => ChangeThumbSize(144)); Menu(modes, "大缩略图", () => ChangeThumbSize(192));

        StyleCombo(sort); StyleCombo(ratingFilter); StyleCombo(interval);
        sort.Items.AddRange(["名称", "修改时间", "文件大小", "评分"]); sort.SelectedIndex = Math.Clamp(library.SortIndex, 0, 3);
        descendingButton.CheckOnClick = true; descendingButton.Checked = library.SortDescending;
        ratingFilter.Items.AddRange(["全部评分", "★ 及以上", "★★ 及以上", "★★★ 及以上", "★★★★ 及以上", "仅 ★★★★★"]); ratingFilter.SelectedIndex = 0;
        tagFilterButton.CheckOnClick = true;
        browseBar.Items.Add(new ToolStripLabel("排序")); browseBar.Items.Add(sort); browseBar.Items.Add(descendingButton); browseBar.Items.Add(new ToolStripSeparator()); browseBar.Items.Add(ratingFilter); browseBar.Items.Add(tagFilterButton);
        Button(browseBar, "清除筛选", () => { filter.Clear(); ratingFilter.SelectedIndex = 0; tagFilterButton.Checked = false; });
        countLabel.Alignment = ToolStripItemAlignment.Right; countLabel.ForeColor = Ui.Muted; browseBar.Items.Add(countLabel);

        Button(imageBar, "‹", () => Next(-1), "上一张 · Page Up / 查看模式 ←"); Button(imageBar, "›", () => Next(1), "下一张 · Page Down / 查看模式 →");
        imageBar.Items.Add(new ToolStripSeparator()); Button(imageBar, "适应", () => ActiveCanvas.Fit(), "适应窗口 · F"); Button(imageBar, "1:1", () => ActiveCanvas.Actual(), "实际像素 · 1");
        Button(imageBar, "−", () => ActiveCanvas.ZoomOut()); imageBar.Items.Add(zoomLabel); Button(imageBar, "+", () => ActiveCanvas.ZoomIn());
        Button(imageBar, "↶", () => canvas.Rotate(-90), "逆时针旋转 · Ctrl+L"); Button(imageBar, "↷", () => canvas.Rotate(90), "顺时针旋转 · Ctrl+R");
        Button(imageBar, "保存副本", () => SaveAs());
        imageBar.Items.Add(new ToolStripSeparator()); slideButton.Click += (_, _) => ToggleSlide(); imageBar.Items.Add(slideButton);
        interval.Items.AddRange(["2 秒", "3 秒", "5 秒", "8 秒"]); interval.SelectedIndex = 1; interval.SelectedIndexChanged += (_, _) => slide.Interval = new[] { 2000, 3000, 5000, 8000 }[Math.Max(0, interval.SelectedIndex)]; imageBar.Items.Add(interval);
        Button(imageBar, "全屏", ToggleFullScreen, "全屏 · F11 / 双击预览");
        propertyButton.CheckOnClick = true; propertyButton.Checked = true; propertyButton.Click += (_, _) => { showProperties = propertyButton.Checked; propertyPanel.Visible = showProperties; }; imageBar.Items.Add(propertyButton);
        Button(imageBar, "上帧", () => ChangeFrame(-1), "GIF / 多页 TIFF 上一帧"); Button(imageBar, "下帧", () => ChangeFrame(1), "GIF / 多页 TIFF 下一帧"); imageBar.Items.Add(frameLabel);
        animationButton.Visible = false; animationButton.Click += (_, _) => Guard(ToggleAnimation); imageBar.Items.Add(animationButton);
    }
    static void StyleCombo(ToolStripComboBox host)
    {
        var combo = host.ComboBox; combo.BackColor = Ui.Card; combo.ForeColor = Ui.Text; combo.FlatStyle = FlatStyle.Flat; combo.DrawMode = DrawMode.OwnerDrawFixed;
        combo.DrawItem += (_, e) =>
        {
            using var brush = new SolidBrush((e.State & DrawItemState.Selected) != 0 ? Ui.Border : Ui.Card); e.Graphics.FillRectangle(brush, e.Bounds);
            if (e.Index >= 0) TextRenderer.DrawText(e.Graphics, combo.Items[e.Index]?.ToString() ?? "", combo.Font, Rectangle.Inflate(e.Bounds, -3, 0), Ui.Text, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
        };
    }
    void BuildLayout()
    {
        var pathBar = new TableLayoutPanel { Dock = DockStyle.Top, Height = 42, ColumnCount = 6, Padding = new(10, 6, 10, 6), BackColor = Ui.Side };
        pathBar.ColumnStyles.Add(new(SizeType.Absolute, 32)); pathBar.ColumnStyles.Add(new(SizeType.Absolute, 32)); pathBar.ColumnStyles.Add(new(SizeType.Absolute, 32)); pathBar.ColumnStyles.Add(new(SizeType.Percent, 100)); pathBar.ColumnStyles.Add(new(SizeType.Absolute, 38)); pathBar.ColumnStyles.Add(new(SizeType.Absolute, 210));
        void PathButton(string text, int column, Action action) { var b = Ui.Button(text, () => Guard(action)); b.Dock = DockStyle.Fill; b.Margin = new(0, 0, 3, 0); pathBar.Controls.Add(b, column, 0); }
        PathButton("←", 0, () => History(-1)); PathButton("→", 1, () => History(1)); PathButton("↑", 2, GoUp); pathBar.Controls.Add(address, 3, 0); PathButton("↻", 4, RefreshFolder); filter.Margin = new(8, 1, 0, 0); pathBar.Controls.Add(filter, 5, 0);
        var folderHeader = Bar(36); Button(folderHeader, "文件夹", PickFolder); Button(folderHeader, "☆ 收藏", FavoriteFolder);
        outer.Panel1.BackColor = Ui.Side; outer.Panel1.Controls.Add(folders); outer.Panel1.Controls.Add(folderHeader);
        outer.Panel2.Controls.Add(inner); inner.Panel1.Controls.Add(gallery); inner.Panel1.Controls.Add(browseBar);
        var preview = new Panel { Dock = DockStyle.Fill, BackColor = Ui.Bg };
        imageTitle.Dock = DockStyle.Top; imageTitle.Height = 38; imageTitle.Padding = new(12, 0, 8, 0); imageTitle.AutoEllipsis = true; imageTitle.BackColor = Ui.Card;
        propertyPanel.Controls.Add(properties); preview.Controls.Add(canvas); preview.Controls.Add(propertyPanel); preview.Controls.Add(filmstrip); preview.Controls.Add(imageTitle); inner.Panel2.Controls.Add(preview);
        status.Dock = DockStyle.Bottom; status.Height = 29; status.Padding = new(10, 0, 8, 0); status.BackColor = Ui.Side; status.AutoEllipsis = true;
        Controls.Add(outer); Controls.Add(status); Controls.Add(imageBar); Controls.Add(pathBar); Controls.Add(commandBar);
    }
    void BuildContextMenu()
    {
        contextMenu = new() { BackColor = Ui.Side, ForeColor = Ui.Text, Renderer = new PhotoStripRenderer(), Font = Ui.Font(9) };
        void Add(string title, Action action) { contextMenu.Items.Add(title, null, (_, _) => Guard(action)); }
        Add("查看图片    Enter", () => SetMode(true)); Add("全屏    F11", ToggleFullScreen); contextMenu.Items.Add(new ToolStripSeparator());
        Add("重命名 / 批量重命名…    F2", RenameSelection); Add("复制文件    Ctrl+C", CopyFiles); Add("复制到…", () => TransferSelection(false)); Add("移动到…", () => TransferSelection(true)); Add("移到回收站…    Delete", DeleteSelection);
        contextMenu.Items.Add(new ToolStripSeparator()); Add("标记 / 取消标记    T", ToggleTag); Add("在资源管理器中显示", Reveal); Add("另存图片…", () => SaveAs());
        Add("批量转换格式 / 缩放导出…", BatchExport);
        gallery.ContextMenuStrip = contextMenu;
    }
    void LayoutPanes(bool initial = true)
    {
        if (outer.Width < 300 || inner.Width < 200 || viewing) return;
        if (initial || outer.SplitterDistance > outer.Width - 260) outer.SplitterDistance = Math.Min(184, Math.Max(100, outer.Width / 5));
        int previewWidth = Math.Clamp((int)(inner.Width * .48), 280, 530);
        if (initial || inner.SplitterDistance > inner.Width - 220) inner.SplitterDistance = Math.Max(140, inner.Width - previewWidth);
    }
    void PopulateRoots()
    {
        loadingTree = true; folders.BeginUpdate();
        try
        {
            folders.Nodes.Clear();
            var quick = folders.Nodes.Add("常用位置");
            AddFolderNode(quick.Nodes, Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "图片"); AddFolderNode(quick.Nodes, Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "桌面");
            foreach (string path in library.FavoriteFolders.Where(Directory.Exists)) AddFolderNode(quick.Nodes, path, "★ " + Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar)));
            quick.Expand(); var computer = folders.Nodes.Add("此电脑");
            foreach (var drive in DriveInfo.GetDrives()) { try { if (drive.IsReady) AddFolderNode(computer.Nodes, drive.RootDirectory.FullName); } catch (IOException) { } }
            computer.Expand();
        }
        finally { folders.EndUpdate(); loadingTree = false; }
    }
    void AddFolderNode(TreeNodeCollection collection, string path, string? label = null)
    {
        if (string.IsNullOrEmpty(path)) return;
        var node = collection.Add(label ?? (Path.GetPathRoot(path) == path ? path : Path.GetFileName(path))); node.Tag = path; node.Nodes.Add("…");
    }
    void LoadChildren(TreeNode node)
    {
        if (node.Tag is not string path || node.Nodes.Count != 1 || node.Nodes[0].Tag != null) return;
        node.Nodes.Clear();
        try
        {
            foreach (string dir in Directory.EnumerateDirectories(path).OrderBy(p => p, StringComparer.CurrentCultureIgnoreCase))
            {
                try { if ((File.GetAttributes(dir) & (FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint)) == 0) AddFolderNode(node.Nodes, dir); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { status.Text = "无法展开文件夹：" + ex.Message; }
    }
    void SyncTree(string path)
    {
        loadingTree = true;
        try
        {
            var computer = folders.Nodes.Cast<TreeNode>().LastOrDefault(); string root = Path.GetPathRoot(path) ?? "";
            TreeNode? node = computer?.Nodes.Cast<TreeNode>().FirstOrDefault(n => Same(n.Tag as string, root));
            if (node == null) return;
            foreach (string part in path[root.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
            {
                LoadChildren(node); var child = node.Nodes.Cast<TreeNode>().FirstOrDefault(n => Same(n.Tag as string, Path.Combine((string)node.Tag!, part)));
                if (child == null) break; node.Expand(); node = child;
            }
            folders.SelectedNode = node; node.EnsureVisible();
        }
        finally { loadingTree = false; }
    }
    void PickFolder()
    {
        using var dialog = new FolderBrowserDialog { Description = "打开图片文件夹", UseDescriptionForTitle = true, SelectedPath = currentFolder ?? Environment.GetFolderPath(Environment.SpecialFolder.MyPictures) };
        if (dialog.ShowDialog(FindForm()) == DialogResult.OK) _ = OpenFolderAsync(dialog.SelectedPath);
    }
    void PickImage()
    {
        using var dialog = new OpenFileDialog { Title = "打开图片", Filter = "图片|" + string.Join(";", PhotoImaging.Extensions.Select(ext => "*" + ext)) + "|所有文件|*.*", CheckFileExists = true };
        if (dialog.ShowDialog(FindForm()) == DialogResult.OK) OpenImage(dialog.FileName);
    }
    public void OpenImage(string path)
    {
        if (fileOperationBusy) { status.Text = "文件整理尚未完成，请稍候再打开图片。"; return; }
        if (!ready) { startupImage = path; return; }
        Guard(() => { path = Path.GetFullPath(path); if (!File.Exists(path)) throw new IOException("图片不存在：" + path); filter.Clear(); ratingFilter.SelectedIndex = 0; tagFilterButton.Checked = false; _ = OpenFolderAsync(Path.GetDirectoryName(path)!, true, path); });
    }
    internal async Task OpenFolderAsync(string path, bool addHistory = true, string? select = null)
    {
        if (disposed || fileOperationBusy) return;
        if (!CanDiscard()) { if (currentFolder != null) SyncTree(currentFolder); return; }
        int version = ++folderVersion; folderCancel?.Cancel(); folderCancel?.Dispose(); folderCancel = new(); var token = folderCancel.Token;
        folderLoading = true; gallery.Enabled = false; filmstrip.Enabled = false;
        StopSlide(); StopAnimation(); ++imageRequest; loadingImage = false; selectedPath = null; metadata = null; canvas.SetImage(null); status.Text = "正在读取文件夹…";
        bool committed = false;
        try
        {
            path = Path.GetFullPath(path); if (!Directory.Exists(path)) throw new DirectoryNotFoundException("文件夹不存在：" + path);
            var entries = await Task.Run(() =>
            {
                var result = new List<PhotoFileEntry>();
                foreach (var info in new DirectoryInfo(path).EnumerateFiles()) { token.ThrowIfCancellationRequested(); if (PhotoImaging.Extensions.Contains(info.Extension)) { try { result.Add(new(info.FullName, info.Length, info.LastWriteTime)); } catch (IOException) { } } }
                return result;
            }, token);
            if (disposed || version != folderVersion) return;
            currentFolder = path; address.Text = path; files.Clear(); files.AddRange(entries); selectedPath = null; frameIndex = 0; metadata = null;
            library.LastFolder = path; SaveLibrary();
            if (addHistory && (historyIndex < 0 || !Same(history[historyIndex], path))) { if (historyIndex < history.Count - 1) history.RemoveRange(historyIndex + 1, history.Count - historyIndex - 1); history.Add(path); historyIndex = history.Count - 1; }
            SyncTree(path); folderLoading = false; committed = true; Populate(select); if (gallery.Items.Count == 0) { canvas.SetImage(null); imageTitle.Text = "当前文件夹没有符合条件的图片"; properties.Text = "打开其他文件夹，或清除搜索、评分与标记筛选。"; }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { if (version == folderVersion) status.Text = ex.Message; }
        finally { if (!disposed && version == folderVersion) { folderLoading = false; gallery.Enabled = true; filmstrip.Enabled = true; if (!committed) SelectionChanged(); } }
    }
    void History(int step) { int next = historyIndex + step; if (next < 0 || next >= history.Count) return; _ = NavigateHistoryAsync(next); }
    async Task NavigateHistoryAsync(int next) { string target = history[next]; await OpenFolderAsync(target, false); if (Same(currentFolder, target)) historyIndex = next; }
    void GoUp() { if (currentFolder != null && Directory.GetParent(currentFolder) is { } parent) _ = OpenFolderAsync(parent.FullName); }
    void RefreshFolder() { if (currentFolder != null) _ = OpenFolderAsync(currentFolder, false, selectedPath); }
    void FavoriteFolder()
    {
        if (currentFolder == null) return;
        var saved = library.FavoriteFolders.FirstOrDefault(p => Same(p, currentFolder)); if (saved == null) library.FavoriteFolders.Add(currentFolder); else library.FavoriteFolders.Remove(saved);
        SaveLibrary(); PopulateRoots(); SyncTree(currentFolder); status.Text = saved == null ? "已收藏当前文件夹" : "已取消文件夹收藏";
    }
    void Populate(string? select = null)
    {
        if (!ready || populating || disposed || folderLoading || restoringFilters) return;
        string? keep = select ?? selectedPath; var selected = select == null ? SelectedPaths() : [];
        var shown = VisibleFiles().ToArray();
        if (canvas.IsModified && keep != null && !shown.Any(f => Same(f.Path, keep)) && !CanDiscard())
        {
            restoringFilters = true;
            try { filterTimer.Stop(); filter.Text = appliedFilter; ratingFilter.SelectedIndex = appliedRating; tagFilterButton.Checked = appliedTag; }
            finally { restoringFilters = false; }
            return;
        }
        populating = true; suppressSelection = true;
        try
        {
            ResetThumbnails(); gallery.BeginUpdate(); filmstrip.BeginUpdate(); gallery.Items.Clear(); filmstrip.Items.Clear(); items.Clear();
            foreach (var entry in shown)
            {
                var item = new ListViewItem(gallery.View == View.Details ? Path.GetFileName(entry.Path) : Caption(entry.Path), 0) { Tag = entry.Path, ToolTipText = entry.Path };
                item.SubItems.Add(Path.GetExtension(entry.Path).TrimStart('.').ToUpperInvariant()); item.SubItems.Add(Bytes(entry.Length)); item.SubItems.Add(entry.Modified.ToString("yyyy-MM-dd HH:mm")); item.SubItems.Add(Stars(entry.Path));
                gallery.Items.Add(item); items[entry.Path] = item;
                filmstrip.Items.Add(new ListViewItem(Path.GetFileName(entry.Path), 0) { Tag = entry.Path });
                if (selected.Contains(entry.Path, StringComparer.OrdinalIgnoreCase) || Same(entry.Path, keep)) item.Selected = true;
            }
            if (gallery.SelectedItems.Count == 0 && gallery.Items.Count > 0) gallery.Items[0].Selected = true;
            if (keep != null && items.TryGetValue(keep, out var chosen)) { chosen.Focused = true; chosen.EnsureVisible(); }
            library.SortIndex = sort.SelectedIndex; library.SortDescending = descendingButton.Checked; SaveLibrary();
            appliedFilter = filter.Text; appliedRating = ratingFilter.SelectedIndex; appliedTag = tagFilterButton.Checked;
        }
        finally { gallery.EndUpdate(); filmstrip.EndUpdate(); suppressSelection = false; populating = false; }
        if (gallery.Items.Count == 0) { selectedPath = null; ++imageRequest; StopAnimation(); metadata = null; canvas.SetImage(null); properties.Clear(); imageTitle.Text = "没有符合条件的图片"; }
        SelectionChanged(); UpdateCounts(); QueueVisibleThumbnails();
    }
    IEnumerable<PhotoFileEntry> VisibleFiles()
    {
        IEnumerable<PhotoFileEntry> query = files.Where(f => Path.GetFileName(f.Path).Contains(filter.Text.Trim(), StringComparison.CurrentCultureIgnoreCase) && library.GetRating(f.Path) >= Math.Max(0, ratingFilter.SelectedIndex) && (!tagFilterButton.Checked || library.IsTagged(f.Path)));
        IOrderedEnumerable<PhotoFileEntry> sorted = sort.SelectedIndex switch
        {
            1 => descendingButton.Checked ? query.OrderByDescending(f => f.Modified) : query.OrderBy(f => f.Modified),
            2 => descendingButton.Checked ? query.OrderByDescending(f => f.Length) : query.OrderBy(f => f.Length),
            3 => descendingButton.Checked ? query.OrderByDescending(f => library.GetRating(f.Path)) : query.OrderBy(f => library.GetRating(f.Path)),
            _ => descendingButton.Checked ? query.OrderByDescending(f => Path.GetFileName(f.Path), PhotoNaturalComparer.Instance) : query.OrderBy(f => Path.GetFileName(f.Path), PhotoNaturalComparer.Instance)
        };
        return sorted.ThenBy(f => f.Path, StringComparer.CurrentCultureIgnoreCase);
    }
    string Caption(string path) => Path.GetFileName(path);
    string Stars(string path) => new('★', library.GetRating(path));
    static string Bytes(long length) => length >= 1024 * 1024 ? $"{length / 1024d / 1024:0.##} MB" : $"{length / 1024d:0.#} KB";
    internal string[] SelectedPaths() => folderLoading ? [] : gallery.SelectedItems.Cast<ListViewItem>().Select(i => (string)i.Tag!).ToArray();
    static bool Same(string? a, string? b) => string.Equals(a?.TrimEnd(Path.DirectorySeparatorChar), b?.TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase);
    void SelectPath(string path)
    {
        if (!items.TryGetValue(path, out var item)) return;
        suppressSelection = true; gallery.SelectedItems.Clear(); item.Selected = true; item.Focused = true; item.EnsureVisible(); suppressSelection = false; SelectionChanged();
    }
    void SelectionChanged()
    {
        if (suppressSelection || disposed || folderLoading) return; UpdateCounts();
        if (gallery.SelectedItems.Count == 0) return;
        var item = gallery.FocusedItem?.Selected == true ? gallery.FocusedItem : gallery.SelectedItems[0]; string path = (string)item.Tag!;
        if (Same(path, selectedPath)) { SyncFilmstrip(); return; }
        if (!CanDiscard()) { if (selectedPath != null) SelectPath(selectedPath); return; }
        selectedPath = path; frameIndex = 0; SyncFilmstrip(); _ = LoadSelectedAsync(path, 0);
    }
    async Task LoadSelectedAsync(string path, int frame, bool animate = true)
    {
        int request = ++imageRequest; StopAnimation(); loadingImage = true; metadata = null; frameLabel.Text = ""; canvas.SetImage(null); imageTitle.Text = "正在加载 · " + Path.GetFileName(path);
        bool entered = false;
        try
        {
            await previewGate.WaitAsync(); entered = true;
            if (disposed || request != imageRequest) return;
            var result = await Task.Run(() =>
            {
                var image = PhotoImaging.Load(path, frame);
                PhotoAnimation? gif = null;
                try
                {
                    var meta = PhotoImaging.ReadMetadata(path, frame);
                    if (animate && meta.FrameCount > 1 && Path.GetExtension(path).Equals(".gif", StringComparison.OrdinalIgnoreCase)) gif = new PhotoAnimation(path);
                    return (Image: image, Meta: meta, Animation: gif);
                }
                catch { image.Dispose(); gif?.Dispose(); throw; }
            });
            if (disposed || request != imageRequest) { result.Image.Dispose(); result.Animation?.Dispose(); return; }
            metadata = result.Meta; canvas.SetImage(result.Image); imageTitle.Text = Path.GetFileName(path); properties.Text = metadata.Details.Replace("\n", "\r\n").Replace("\r\r\n", "\r\n") + "\r\n\r\n" + path;
            frameLabel.Text = metadata.FrameCount > 1 ? $"{frame + 1}/{metadata.FrameCount} 帧" : ""; UpdateImageStatus(); SyncFullImage();
            animation = result.Animation; animationLoop = 0; animationButton.Visible = metadata.FrameCount > 1 && Path.GetExtension(path).Equals(".gif", StringComparison.OrdinalIgnoreCase);
            animationButton.Text = animation == null ? "GIF 播放" : "GIF 暂停";
            if (animation != null && Visible) { animationPlaying = true; animationTimer.Interval = animation.DelayMs(frame); animationTimer.Start(); }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or OutOfMemoryException or NotSupportedException or System.Runtime.InteropServices.ExternalException)
        { if (request == imageRequest && !disposed) { metadata = null; canvas.SetImage(null); imageTitle.Text = "无法预览 · " + Path.GetFileName(path); properties.Text = ex.Message; status.Text = "文件损坏或该图片编码不受支持。"; } }
        finally { if (entered) previewGate.Release(); if (request == imageRequest) loadingImage = false; }
    }
    void SyncFilmstrip()
    {
        suppressSelection = true;
        try { filmstrip.SelectedItems.Clear(); if (selectedPath != null && items.TryGetValue(selectedPath, out var item) && item.Index < filmstrip.Items.Count) { filmstrip.Items[item.Index].Selected = true; if (viewing) filmstrip.Items[item.Index].EnsureVisible(); } }
        finally { suppressSelection = false; }
    }
    void Next(int step)
    {
        if (gallery.Items.Count == 0) return;
        int current = selectedPath != null && items.TryGetValue(selectedPath, out var item) ? item.Index : -1;
        SelectPath((string)gallery.Items[(current + step + gallery.Items.Count) % gallery.Items.Count].Tag!);
    }
    void ChangeFrame(int step)
    {
        if (metadata == null || metadata.FrameCount < 2 || selectedPath == null || !CanDiscard()) return;
        frameIndex = (frameIndex + step + metadata.FrameCount) % metadata.FrameCount; _ = LoadSelectedAsync(selectedPath, frameIndex, false);
    }
    void ToggleAnimation()
    {
        if (animationPlaying) { PauseAnimation(); return; }
        if (!CanDiscard() || selectedPath == null) return;
        if (animation == null) { _ = LoadSelectedAsync(selectedPath, frameIndex, true); return; }
        animationLoop = 0; animationPlaying = true; animationButton.Text = "GIF 暂停"; animationTimer.Interval = animation.DelayMs(frameIndex); animationTimer.Start();
    }
    void PauseAnimation() { animationPlaying = false; animationTimer.Stop(); animationButton.Text = "GIF 播放"; }
    void StopAnimation() { PauseAnimation(); animation?.Dispose(); animation = null; animationButton.Visible = false; }
    async Task AdvanceAnimationAsync()
    {
        animationTimer.Stop(); var current = animation; int request = imageRequest;
        if (!animationPlaying || current == null || disposed) return;
        int next = frameIndex + 1;
        if (next >= current.FrameCount)
        {
            next = 0; animationLoop++;
            if (current.TotalLoops > 0 && animationLoop >= current.TotalLoops) { PauseAnimation(); return; }
        }
        try
        {
            var bitmap = await Task.Run(() => current.ReadFrame(next));
            if (disposed || !ReferenceEquals(animation, current) || request != imageRequest || !animationPlaying) { bitmap.Dispose(); return; }
            frameIndex = next; replacingAnimationFrame = true;
            try { canvas.SetFrame(bitmap); } finally { replacingAnimationFrame = false; }
            frameLabel.Text = $"{next + 1}/{current.FrameCount} 帧";
            animationTimer.Interval = current.DelayMs(next); animationTimer.Start();
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or InvalidOperationException or OutOfMemoryException or System.Runtime.InteropServices.ExternalException)
        { if (!disposed && ReferenceEquals(animation, current)) { PauseAnimation(); status.Text = "GIF 播放已暂停：" + ex.Message; } }
    }
    void UpdateCounts() { countLabel.Text = $"{gallery.Items.Count} / {files.Count} 张  ·  已选 {gallery.SelectedItems.Count}"; if (selectedPath == null) status.Text = currentFolder ?? "打开文件夹，或将图片拖入这里"; }
    void UpdateImageStatus()
    {
        if (disposed) return; zoomLabel.Text = $"{ActiveCanvas.ZoomPercent:0}%";
        if (selectedPath == null) return;
        int index = items.TryGetValue(selectedPath, out var item) ? item.Index + 1 : 0;
        imageTitle.Text = Path.GetFileName(selectedPath) + (canvas.IsModified ? "  ·  已编辑" : "");
        status.Text = $"{index} / {gallery.Items.Count}  ·  {canvas.ImageSize.Width} × {canvas.ImageSize.Height}  ·  {ActiveCanvas.ZoomPercent:0}%  ·  {Path.GetFileName(selectedPath)}" + (canvas.IsModified ? "  ·  编辑尚未保存" : "") + (slide.Enabled ? "  ·  幻灯片播放中" : "");
        if (fullCaption != null) fullCaption.Text = status.Text + "       Esc 退出全屏";
    }
    void ResetThumbnails()
    {
        ++thumbnailVersion; thumbnailCancel?.Cancel(); thumbnailCancel?.Dispose(); thumbnailCancel = new(); thumbQueue.Clear(); thumbPending.Clear(); thumbIndices.Clear(); thumbOrder.Clear(); thumbs.Images.Clear();
        using var placeholder = new Bitmap(thumbs.ImageSize.Width, thumbs.ImageSize.Height); using (var g = Graphics.FromImage(placeholder)) { g.Clear(Ui.Card); using var pen = new Pen(Ui.Border, 2); g.DrawRectangle(pen, 18, 18, placeholder.Width - 37, placeholder.Height - 37); } thumbs.Images.Add(placeholder);
    }
    void QueueVisibleThumbnails()
    {
        if (disposed || !Visible || gallery.Items.Count == 0) return;
        var list = viewing ? filmstrip : gallery; var indices = new HashSet<int>();
        for (int y = 12; y < list.ClientSize.Height; y += 28) for (int x = 12; x < list.ClientSize.Width; x += 52) if (list.GetItemAt(x, y) is { } hit) indices.Add(hit.Index);
        if (indices.Count == 0) for (int i = 0; i < Math.Min(40, gallery.Items.Count); i++) indices.Add(i);
        if (selectedPath != null && items.TryGetValue(selectedPath, out var selected)) indices.Add(selected.Index);
        int first = Math.Max(0, indices.Min() - 8), last = Math.Min(gallery.Items.Count - 1, indices.Max() + 16);
        for (int i = first; i <= last; i++) { string path = (string)gallery.Items[i].Tag!; if (!thumbIndices.ContainsKey(path) && thumbPending.Add(path)) thumbQueue.Enqueue(path); }
        if (!thumbWorker) _ = PumpThumbnailsAsync(thumbnailVersion, thumbnailCancel?.Token ?? CancellationToken.None);
    }
    async Task PumpThumbnailsAsync(int version, CancellationToken token)
    {
        thumbWorker = true;
        try
        {
            while (thumbQueue.Count > 0 && !disposed && version == thumbnailVersion)
            {
                string path = thumbQueue.Dequeue(); Bitmap? bitmap = null;
                try { Size size = thumbs.ImageSize; bitmap = await Task.Run(() => PhotoImaging.Thumbnail(path, size), token); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or OutOfMemoryException or OperationCanceledException or NotSupportedException or System.Runtime.InteropServices.ExternalException) { }
                if (disposed || version != thumbnailVersion || token.IsCancellationRequested) { bitmap?.Dispose(); return; }
                // Failed thumbnails stay pending until refresh, avoiding repeated corrupt-file decoding.
                if (bitmap == null) continue;
                using (bitmap)
                {
                    int slot;
                    if (thumbIndices.Count >= 480)
                    {
                        string evicted = thumbOrder.Dequeue(); slot = thumbIndices[evicted]; thumbIndices.Remove(evicted); thumbPending.Remove(evicted);
                        if (items.TryGetValue(evicted, out var old)) { old.ImageIndex = 0; filmstrip.Items[old.Index].ImageIndex = 0; } thumbs.Images[slot] = bitmap;
                    }
                    else { slot = thumbs.Images.Count; thumbs.Images.Add(bitmap); }
                    thumbIndices[path] = slot; thumbOrder.Enqueue(path);
                    if (items.TryGetValue(path, out var item)) { item.ImageIndex = slot; filmstrip.Items[item.Index].ImageIndex = slot; }
                }
            }
        }
        finally { thumbWorker = false; }
    }
    void ChangeThumbSize(int size) { library.ThumbnailSize = size; SaveLibrary(); thumbs.ImageSize = new(size, size * 3 / 4); filmstrip.Height = size * 3 / 4 + 36; Populate(); }
    void SetListView(View view) { gallery.View = view; foreach (ListViewItem item in gallery.Items) item.Text = view == View.Details ? Path.GetFileName((string)item.Tag!) : Caption((string)item.Tag!); QueueVisibleThumbnails(); }
    void SetMode(bool value)
    {
        viewing = value; outer.Panel1Collapsed = value; inner.Panel1Collapsed = value; filmstrip.Visible = value; manageButton.Checked = !value; viewButton.Checked = value; propertyPanel.Visible = showProperties;
        if (!value) LayoutPanes(); if (value) canvas.Focus(); else gallery.Focus(); SyncFilmstrip(); QueueVisibleThumbnails();
    }
    PhotoCanvas ActiveCanvas => fullCanvas ?? canvas;
    void ToggleSlide()
    {
        if (slide.Enabled) { StopSlide(); return; }
        if (gallery.Items.Count == 0 || !CanDiscard()) return;
        if (selectedPath == null) Next(1); SetMode(true); slide.Start(); slideButton.Text = "暂停"; slideButton.Checked = true; UpdateImageStatus();
    }
    void StopSlide() { slide.Stop(); slideButton.Text = "播放"; slideButton.Checked = false; UpdateImageStatus(); }
    void ToggleFullScreen()
    {
        if (fullWindow != null) { fullWindow.Close(); return; }
        if (canvas.CurrentImage == null) return;
        using var window = new Form { Text = "星环看图", FormBorderStyle = FormBorderStyle.None, Bounds = Screen.FromControl(this).Bounds, StartPosition = FormStartPosition.Manual, BackColor = Color.Black, KeyPreview = true };
        fullWindow = window; fullCanvas = new() { Dock = DockStyle.Fill, BackColor = Color.Black };
        fullCaption = Ui.Label("", 10, Ui.Text); fullCaption.Dock = DockStyle.Bottom; fullCaption.Height = 38; fullCaption.Padding = new(18, 0, 8, 0); fullCaption.BackColor = Ui.Side;
        var toolbar = Bar(38); Button(toolbar, "‹ 上一张", () => Next(-1)); Button(toolbar, "下一张 ›", () => Next(1)); Button(toolbar, "适应窗口", () => fullCanvas?.Fit()); Button(toolbar, "1:1", () => fullCanvas?.Actual()); Button(toolbar, "播放 / 暂停", ToggleSlide); Button(toolbar, "退出全屏", window.Close);
        fullCanvas.ViewChanged += (_, _) => UpdateImageStatus(); fullCanvas.DoubleClick += (_, _) => window.Close(); window.Controls.Add(fullCanvas); window.Controls.Add(fullCaption); window.Controls.Add(toolbar);
        window.KeyDown += (_, e) =>
        {
            if (e.KeyCode is Keys.Escape or Keys.F11) window.Close(); else if (e.KeyCode is Keys.Right or Keys.PageDown) Next(1); else if (e.KeyCode is Keys.Left or Keys.PageUp) Next(-1);
            else if (e.KeyCode == Keys.Space) ToggleSlide(); else if (e.KeyCode == Keys.F) fullCanvas?.Fit(); else if (e.KeyCode == Keys.D1) fullCanvas?.Actual();
            else if (e.KeyCode is Keys.Add or Keys.Oemplus) fullCanvas?.ZoomIn(); else if (e.KeyCode is Keys.Subtract or Keys.OemMinus) fullCanvas?.ZoomOut(); else return;
            e.Handled = true; e.SuppressKeyPress = true;
        };
        SyncFullImage();
        try { window.ShowDialog(FindForm()); } finally { fullCanvas = null; fullSource = null; fullCaption = null; fullWindow = null; StopSlide(); }
    }
    void SyncFullImage()
    {
        if (fullCanvas == null || ReferenceEquals(fullSource, canvas.CurrentImage)) return;
        fullSource = canvas.CurrentImage;
        if (fullSource == null) fullCanvas.SetImage(null);
        else if (replacingAnimationFrame) fullCanvas.SetFrame(new Bitmap(fullSource));
        else fullCanvas.SetImage(new Bitmap(fullSource));
        UpdateImageStatus();
    }
    bool CanDiscard()
    {
        if (!canvas.IsModified) return true; StopSlide();
        var answer = MessageBox.Show(fullWindow ?? FindForm(), "当前图片有未保存的编辑。是否先保存副本？\n选择“否”会放弃本次编辑。", "保留图片编辑", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
        if (answer == DialogResult.Cancel) return false;
        if (answer == DialogResult.Yes) return SaveAs();
        canvas.Reset(); canvas.MarkSaved(); return true;
    }
    bool SaveAs()
    {
        if (canvas.CurrentImage == null) return false;
        using var dialog = new SaveFileDialog { Title = "保存当前画面（静态图片副本）", FileName = Path.GetFileNameWithoutExtension(selectedPath ?? "图片") + "-编辑.png", Filter = "PNG 图片|*.png|JPEG 图片|*.jpg|BMP 图片|*.bmp|TIFF 图片|*.tif", AddExtension = true, OverwritePrompt = true };
        StopSlide(); PauseAnimation(); if (dialog.ShowDialog(fullWindow ?? FindForm()) != DialogResult.OK) return false;
        try
        {
            // Encode to a sibling temporary file before replacing an existing destination.
            string temp = Path.Combine(Path.GetDirectoryName(dialog.FileName)!, ".orbit-" + Guid.NewGuid().ToString("N") + ".tmp");
            ImageFormat format = Path.GetExtension(dialog.FileName).ToLowerInvariant() switch
            {
                ".jpg" or ".jpeg" => ImageFormat.Jpeg, ".bmp" => ImageFormat.Bmp, ".tif" or ".tiff" => ImageFormat.Tiff, ".png" => ImageFormat.Png,
                _ => throw new IOException("请使用 PNG、JPG、BMP 或 TIFF 扩展名保存。")
            };
            try
            {
                using var copy = canvas.CopyImage();
                if (format.Guid == ImageFormat.Jpeg.Guid)
                {
                    using var opaque = new Bitmap(copy.Width, copy.Height, PixelFormat.Format24bppRgb); using (var g = Graphics.FromImage(opaque)) { g.Clear(Color.White); g.DrawImageUnscaled(copy, 0, 0); }
                    var codec = ImageCodecInfo.GetImageEncoders().First(c => c.FormatID == ImageFormat.Jpeg.Guid); using var parameters = new EncoderParameters(1); parameters.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, 94L); opaque.Save(temp, codec, parameters);
                }
                else copy.Save(temp, format);
                File.Move(temp, dialog.FileName, true);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
            canvas.MarkSaved();
            try { RefreshSavedFile(dialog.FileName); status.Text = "已保存：" + dialog.FileName; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or System.Runtime.InteropServices.ExternalException) { status.Text = "图片已保存，列表信息刷新失败：" + ex.Message; }
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or System.Runtime.InteropServices.ExternalException) { Error("保存失败", ex); return false; }
    }
    void RefreshSavedFile(string path)
    {
        if (!Same(Path.GetDirectoryName(path), currentFolder)) return;
        var info = new FileInfo(path); files.RemoveAll(f => Same(f.Path, path)); files.Add(new(path, info.Length, info.LastWriteTime));
        if (Same(path, selectedPath))
        {
            metadata = PhotoImaging.ReadMetadata(path); frameIndex = 0; frameLabel.Text = "";
            properties.Text = metadata.Details.Replace("\n", "\r\n").Replace("\r\r\n", "\r\n") + "\r\n\r\n" + path;
        }
        Populate();
    }
    void EditImage(string kind)
    {
        if (canvas.CurrentImage == null) return; StopSlide(); PauseAnimation();
        Bitmap? result = kind switch { "resize" => PhotoEditor.Resize(FindForm()!, canvas.CurrentImage), "adjust" => PhotoEditor.Adjust(FindForm()!, canvas.CurrentImage), _ => PhotoEditor.Crop(FindForm()!, canvas.CurrentImage) };
        if (result != null) canvas.ApplyEdit(result);
    }
    void Rate(int value) { var paths = SelectedPaths(); if (paths.Length == 0) return; library.SetRating(paths, value); SaveLibrary(); Populate(); }
    void ToggleTag() { var paths = SelectedPaths(); if (paths.Length == 0) return; library.SetTagged(paths, !paths.All(library.IsTagged)); SaveLibrary(); Populate(); }
    void CopyFiles() { var paths = SelectedPaths(); if (paths.Length == 0) return; var collection = new System.Collections.Specialized.StringCollection(); collection.AddRange(paths); Clipboard.SetFileDropList(collection); status.Text = $"已复制 {paths.Length} 个文件"; }
    void CopyPaths() { var paths = SelectedPaths(); if (paths.Length > 0) Clipboard.SetText(string.Join(Environment.NewLine, paths)); }
    void Reveal() { if (selectedPath != null) Process.Start(new ProcessStartInfo("explorer.exe", "/select,\"" + selectedPath + "\"") { UseShellExecute = true }); }
    void CompareSelection()
    {
        var paths = SelectedPaths(); if (paths.Length != 2) { status.Text = "按住 Ctrl 选择两张图片后，再点击“整理 → 并排比较”。"; return; }
        StopSlide(); PhotoCompare.Show(FindForm()!, paths);
    }
    void BatchExport()
    {
        var paths = SelectedPaths(); if (paths.Length == 0) return; StopSlide(); PauseAnimation();
        PhotoBatchExport.Show(FindForm()!, paths);
        if (canvas.IsModified) status.Text = "批量导出已关闭。当前预览的编辑可另存副本；批量导出读取磁盘原图。";
        else RefreshFolder();
    }
    void RenameSelection()
    {
        var paths = SelectedPaths(); if (paths.Length == 0 || !CanDiscard()) return; StopSlide();
        string? input = Prompt(paths.Length == 1 ? "重命名图片" : $"批量重命名 {paths.Length} 张图片", paths.Length == 1 ? "新文件名（含扩展名）" : "名称前缀，将生成 前缀-001、前缀-002…", paths.Length == 1 ? Path.GetFileName(paths[0]) : "照片");
        if (input == null) return;
        if (string.IsNullOrWhiteSpace(input) || input.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || input is "." or "..") throw new IOException("请输入有效的文件名。");
        var plan = paths.Select((p, i) => (Source: p, Destination: Path.Combine(Path.GetDirectoryName(p)!, paths.Length == 1 ? input : $"{input}-{i + 1:000}{Path.GetExtension(p)}"))).ToArray();
        _ = RunFileOperationAsync(() => PhotoFileActions.Rename(plan), true, "重命名", true);
    }
    void TransferSelection(bool move)
    {
        var paths = SelectedPaths(); if (paths.Length == 0 || !CanDiscard()) return; StopSlide();
        using var dialog = new FolderBrowserDialog { Description = move ? "移动图片到文件夹" : "复制图片到文件夹", UseDescriptionForTitle = true, SelectedPath = currentFolder ?? "" };
        if (dialog.ShowDialog(FindForm()) != DialogResult.OK) return;
        string destination = dialog.SelectedPath;
        _ = RunFileOperationAsync(() => PhotoFileActions.Transfer(paths, destination, move), move, move ? "移动" : "复制", false);
    }
    async Task RunFileOperationAsync(Func<PhotoFileResult> action, bool moveMetadata, string label, bool selectDestination)
    {
        if (fileOperationBusy) return; fileOperationBusy = true; Enabled = false; UseWaitCursor = true; StopSlide(); StopAnimation();
        status.Text = $"正在{label}文件，请稍候…";
        try
        {
            var result = await Task.Run(action); if (disposed) return;
            if (moveMetadata) { try { library.RenameMetadata(result.Completed); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { result.Errors.Add("文件已处理，但评分记录保存失败：" + ex.Message); } }
            fileOperationBusy = false;
            string? selected = selectDestination && result.Completed.Count > 0 ? result.Completed[0].Destination : selectedPath;
            if (currentFolder != null) await OpenFolderAsync(currentFolder, false, selected);
            string summary = $"已{label} {result.Completed.Count} 个文件。";
            status.Text = summary;
            if (result.Errors.Count > 0) MessageBox.Show(FindForm(), summary + "\n\n未处理：\n" + string.Join("\n", result.Errors.Take(12)), "整理图片", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException) { if (!disposed) Error("文件操作未完成", ex); }
        finally { fileOperationBusy = false; if (!disposed) { Enabled = true; UseWaitCursor = false; } }
    }
    void DeleteSelection()
    {
        var paths = SelectedPaths(); if (paths.Length == 0 || !CanDiscard()) return; StopSlide();
        if (MessageBox.Show(FindForm(), $"将选中的 {paths.Length} 张图片移到回收站？", "移到回收站", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
        var errors = new List<string>();
        foreach (string path in paths) { try { FileSystem.DeleteFile(path, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin, UICancelOption.ThrowException); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OperationCanceledException) { errors.Add(Path.GetFileName(path) + "：" + ex.Message); } }
        RefreshFolder(); if (errors.Count > 0) MessageBox.Show(FindForm(), string.Join("\n", errors.Take(10)), "部分图片未删除", MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }
    void PrintImage()
    {
        if (canvas.CurrentImage == null) return; StopSlide(); PauseAnimation(); using var snapshot = canvas.CopyImage(); using var document = new PrintDocument();
        document.DocumentName = Path.GetFileName(selectedPath ?? "星环图片"); document.PrintPage += (_, e) => { if (e.Graphics == null) return; float ratio = Math.Min(e.MarginBounds.Width / (float)snapshot.Width, e.MarginBounds.Height / (float)snapshot.Height); var size = new SizeF(snapshot.Width * ratio, snapshot.Height * ratio); e.Graphics.DrawImage(snapshot, e.MarginBounds.X + (e.MarginBounds.Width - size.Width) / 2, e.MarginBounds.Y + (e.MarginBounds.Height - size.Height) / 2, size.Width, size.Height); };
        using var dialog = new PrintDialog { Document = document, UseEXDialog = true }; if (dialog.ShowDialog(FindForm()) == DialogResult.OK) document.Print();
    }
    string? Prompt(string title, string description, string value)
    {
        using var form = new Form { Text = title, ClientSize = new(440, 170), StartPosition = FormStartPosition.CenterParent, FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false, BackColor = Ui.Bg, ForeColor = Ui.Text, Font = Ui.Font(9) };
        var label = Ui.Label(description, 9); label.SetBounds(20, 14, 400, 35); var input = new TextBox { Text = value, BackColor = Ui.Card, ForeColor = Ui.Text }; input.SetBounds(20, 55, 400, 28);
        var ok = Ui.Button("确定", () => form.DialogResult = DialogResult.OK, true); ok.SetBounds(200, 112, 104, 36); var cancel = Ui.Button("取消", () => form.DialogResult = DialogResult.Cancel); cancel.SetBounds(316, 112, 104, 36);
        form.Controls.AddRange([label, input, ok, cancel]); form.AcceptButton = ok; form.CancelButton = cancel; form.Shown += (_, _) => { input.Focus(); input.SelectAll(); };
        return form.ShowDialog(FindForm()) == DialogResult.OK ? input.Text.Trim() : null;
    }
    void SetDefault() { PhotoIntegration.Register(); Process.Start(new ProcessStartInfo("ms-settings:defaultapps") { UseShellExecute = true }); }
    void ShowHelp() => MessageBox.Show(FindForm(), "打开：Ctrl+O 图片 / Ctrl+Shift+O 文件夹\n导航：Alt+← / Alt+→ 历史，Alt+↑ 上级，F5 刷新\n查看：Enter 查看，Esc 返回管理，F11 全屏\n切图：Page Up / Page Down；查看模式 ← / →\n缩放：滚轮，F 适应，1 原始大小；按住鼠标拖动平移\n幻灯片：Space 播放 / 暂停\n编辑：Ctrl+L / R 旋转，Ctrl+Z 撤销，Ctrl+Shift+S 保存副本\n整理：Ctrl+A 全选，Ctrl+C 复制文件，F2 重命名，Delete 回收站\n比较：Ctrl+M（选两张）；批量转换：整理菜单\n评分：Ctrl+0～5；T 标记；Ctrl+F 搜索\n\nGIF 自动播放，可暂停并逐帧查看；多页 TIFF 支持翻页。\n评分、标记和收藏保存在工具箱中。另存输出当前静态画面。", "星环看图 · 快捷键", MessageBoxButtons.OK, MessageBoxIcon.Information);
    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (ContainsFocus && !IsTextEditing())
        {
            if (keyData >= (Keys.Control | Keys.D0) && keyData <= (Keys.Control | Keys.D5)) { Guard(() => Rate((int)(keyData & Keys.KeyCode) - (int)Keys.D0)); return true; }
            Action? action = keyData switch
            {
                Keys.Control | Keys.O => PickImage, Keys.Control | Keys.Shift | Keys.O => PickFolder, Keys.F5 => RefreshFolder,
                Keys.Alt | Keys.Left => () => History(-1), Keys.Alt | Keys.Right => () => History(1), Keys.Alt | Keys.Up => GoUp,
                Keys.Enter => () => SetMode(true), Keys.Escape => () => { StopSlide(); SetMode(false); }, Keys.F11 => ToggleFullScreen,
                Keys.PageDown => () => Next(1), Keys.PageUp => () => Next(-1), Keys.Right when viewing => () => Next(1), Keys.Left when viewing => () => Next(-1),
                Keys.Space => ToggleSlide, Keys.F => () => ActiveCanvas.Fit(), Keys.D1 => () => ActiveCanvas.Actual(),
                Keys.Add or Keys.Oemplus => () => ActiveCanvas.ZoomIn(), Keys.Subtract or Keys.OemMinus => () => ActiveCanvas.ZoomOut(),
                Keys.Control | Keys.L => () => canvas.Rotate(-90), Keys.Control | Keys.R => () => canvas.Rotate(90), Keys.Control | Keys.Z => () => canvas.Undo(),
                Keys.Control | Keys.Shift | Keys.S => () => SaveAs(), Keys.Control | Keys.P => PrintImage,
                Keys.Control | Keys.C => CopyFiles, Keys.Control | Keys.Shift | Keys.C => CopyPaths, Keys.Control | Keys.Enter => Reveal, Keys.Control | Keys.M => CompareSelection,
                Keys.Control | Keys.A => SelectAllImages,
                Keys.F2 => RenameSelection, Keys.Delete => DeleteSelection, Keys.T => ToggleTag, Keys.F1 => ShowHelp, _ => null
            };
            if (action != null) { Guard(action); return true; }
        }
        if (ContainsFocus && keyData == (Keys.Control | Keys.F)) { filter.Focus(); filter.SelectAll(); return true; }
        return base.ProcessCmdKey(ref msg, keyData);
    }
    bool IsTextEditing() => address.Focused || filter.Focused || properties.Focused || sort.Focused || ratingFilter.Focused || interval.Focused;
    void SelectAllImages()
    {
        suppressSelection = true; gallery.BeginUpdate();
        try { foreach (ListViewItem item in gallery.Items) item.Selected = true; }
        finally { gallery.EndUpdate(); suppressSelection = false; }
        UpdateCounts();
    }
    void SaveLibrary() { try { library.Save(); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { status.Text = "配置未保存：" + ex.Message; } }
    void Guard(Action action) { try { action(); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or OutOfMemoryException or System.ComponentModel.Win32Exception or System.Runtime.InteropServices.ExternalException) { Error("操作未完成", ex); } }
    void Error(string title, Exception ex) => MessageBox.Show(fullWindow ?? FindForm(), ex.Message, title, MessageBoxButtons.OK, MessageBoxIcon.Warning);
    internal string? CurrentPath => selectedPath;
    internal int VisibleImageCount => gallery.Items.Count;
    internal bool IsImageLoading => loadingImage;
    internal PhotoCanvas PreviewCanvas => canvas;
    internal bool CanClose() { if (fileOperationBusy) { status.Text = "文件操作正在进行，请等待完成后退出。"; return false; } return CanDiscard(); }
    protected override void Dispose(bool disposing)
    {
        if (disposing && !disposed)
        {
            disposed = true; ++imageRequest; ++folderVersion; ++thumbnailVersion; folderCancel?.Cancel(); folderCancel?.Dispose(); thumbnailCancel?.Cancel(); thumbnailCancel?.Dispose();
            StopAnimation(); animationTimer.Dispose(); slide.Dispose(); thumbTimer.Dispose(); filterTimer.Dispose(); fullWindow?.Close(); contextMenu?.Dispose(); thumbs.Dispose();
        }
        base.Dispose(disposing);
    }
}

internal sealed record PhotoFileEntry(string Path, long Length, DateTime Modified);
internal sealed class PhotoNaturalComparer : IComparer<string>
{
    public static readonly PhotoNaturalComparer Instance = new();
    public int Compare(string? x, string? y) => StrCmpLogicalW(x ?? "", y ?? "");
    [System.Runtime.InteropServices.DllImport("shlwapi.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    static extern int StrCmpLogicalW(string x, string y);
}
internal sealed class PhotoStripRenderer : ToolStripProfessionalRenderer
{
    public PhotoStripRenderer() : base(new PhotoColors()) { RoundedEdges = false; }
    protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e) { e.TextColor = e.Item.Enabled ? (e.Item is ToolStripButton { Checked: true } ? Ui.Cyan : e.Item.ForeColor) : Ui.Muted; base.OnRenderItemText(e); }
    protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e) { using var pen = new Pen(Ui.Border); e.Graphics.DrawLine(pen, 0, e.ToolStrip.Height - 1, e.ToolStrip.Width, e.ToolStrip.Height - 1); }
    sealed class PhotoColors : ProfessionalColorTable
    {
        public override Color ToolStripDropDownBackground => Ui.Side;
        public override Color MenuItemSelected => Ui.Card;
        public override Color MenuItemBorder => Ui.Border;
        public override Color MenuBorder => Ui.Border;
        public override Color ImageMarginGradientBegin => Ui.Side;
        public override Color ImageMarginGradientMiddle => Ui.Side;
        public override Color ImageMarginGradientEnd => Ui.Side;
        public override Color ButtonSelectedHighlight => Ui.Card;
        public override Color ButtonSelectedGradientBegin => Ui.Card;
        public override Color ButtonSelectedGradientMiddle => Ui.Card;
        public override Color ButtonSelectedGradientEnd => Ui.Card;
        public override Color ButtonPressedGradientBegin => Ui.Border;
        public override Color ButtonPressedGradientMiddle => Ui.Border;
        public override Color ButtonPressedGradientEnd => Ui.Border;
        public override Color ButtonCheckedGradientBegin => Ui.Border;
        public override Color ButtonCheckedGradientMiddle => Ui.Border;
        public override Color ButtonCheckedGradientEnd => Ui.Border;
        public override Color SeparatorDark => Ui.Border;
        public override Color SeparatorLight => Ui.Side;
    }
}
