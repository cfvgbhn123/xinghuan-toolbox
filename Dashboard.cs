using System.Diagnostics;
using System.Text;

namespace NetSentinel;

internal sealed class Dashboard : Form
{
    readonly Storage storage;
    Settings settings;
    SavedState saved;
    readonly TrafficCollector collector = new();
    readonly AdapterSampler adapters = new();
    readonly ThresholdTracker downTracker = new(), upTracker = new();
    readonly NotifyIcon? tray;
    readonly bool embedded;
    bool begun;
    public event Action<string, string>? Notification;
    public event Action? HomeRequested;
    public int SamplingTicks { get; private set; }
    public double DownloadRate => downRate;
    public double UploadRate => upRate;
    public string CollectorStatus => collector.Status;
    public long DownloadTotal => saved.AdapterDownload;
    public long UploadTotal => saved.AdapterUpload;
    public void StartModule() { if (!begun) Begin(); }
    public void ShowAlerts() { tabs.SelectedIndex = 2; RefreshTables(); }
    readonly System.Windows.Forms.Timer timer = new() { Interval = 1000 };
    readonly Stopwatch elapsed = Stopwatch.StartNew();
    readonly MetricCard download = new("↓  实时下载", Theme.Down), upload = new("↑  实时上传", Theme.Up), totalDown = new("累计下载 · 所选网卡", Theme.Down), totalUp = new("累计上传 · 所选网卡", Theme.Up);
    readonly TrafficChart chart = new() { Dock = DockStyle.Fill };
    readonly DataGridView liveGrid = Theme.Grid(), appGrid = Theme.Grid(), alertGrid = Theme.Grid();
    readonly Label status = new(), period = new(), topDown = new(), topUp = new();
    readonly TabControl tabs = new() { Dock = DockStyle.Fill };
    readonly ComboBox adapterSelect = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 245, BackColor = Theme.Panel, ForeColor = Theme.Text };
    readonly TextBox filter = new() { Width = 165, PlaceholderText = "搜索进程名 / PID / 路径", BackColor = Theme.Panel, ForeColor = Theme.Text, BorderStyle = BorderStyle.FixedSingle };
    readonly List<AlertRecord> alerts;
    List<LiveUsage> live = [];
    bool sortUp, exiting, hiddenTip, initializing = true, smoke, startHidden;
    double previousTime, lastSave, lastLog;
    DateTime lastDate = DateTime.Today;
    double downRate, upRate;
    long logDown, logUp;
    double peakDown, peakUp;

    public Dashboard(bool smokeTest, bool background, bool embedded = false)
    {
        this.embedded = embedded; smoke = smokeTest; startHidden = background;
        storage = new Storage(smoke ? Path.Combine(Path.GetTempPath(), "NetSentinel-Smoke") : null);
        settings = storage.Load<Settings>("settings.json"); saved = storage.Load<SavedState>("totals.json");
        storage.Prune(settings.RetentionDays); alerts = storage.ReadAlerts();
        Text = "流量哨兵 · 网络流量预警分析控制台 · v" + Program.AppVersion; BackColor = Theme.Bg; ForeColor = Theme.Text; Font = Theme.Font();
        ClientSize = new(1260, 870); MinimumSize = new(1040, 780); StartPosition = FormStartPosition.CenterScreen; DoubleBuffered = true;
        Icon = CreateIcon();
        var menu = new ContextMenuStrip(); menu.Items.Add("打开控制台", null, (_, _) => Restore()); menu.Items.Add("预警设置", null, (_, _) => OpenSettings()); menu.Items.Add(new ToolStripSeparator()); menu.Items.Add("退出监控", null, (_, _) => Exit());
        if (!embedded)
        {
        tray = new NotifyIcon { Icon = Icon, Text = "流量哨兵 · 网络流量监控", Visible = !smoke, ContextMenuStrip = menu };
        tray.DoubleClick += (_, _) => Restore(); tray.BalloonTipClicked += (_, _) => Restore();
        }
        else { menu.Dispose(); TopLevel = false; FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; MinimumSize = Size.Empty; }
        BuildLayout(); PopulateAdapters(); initializing = false;
        filter.TextChanged += (_, _) => RefreshTables();
        adapterSelect.SelectedIndexChanged += (_, _) => ChangeAdapter();
        FormClosing += OnClosing;
        Resize += (_, _) => { if (WindowState == FormWindowState.Minimized && !smoke) Hide(); };
        if (!embedded) Shown += (_, _) => StartModule();
    }
    void BuildLayout()
    {
        var root = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new(22, 12, 22, 12), ColumnCount = 1, RowCount = 8, BackColor = Theme.Bg };
        root.RowStyles.Add(new(SizeType.Absolute, 66)); root.RowStyles.Add(new(SizeType.Absolute, 45)); root.RowStyles.Add(new(SizeType.Absolute, 127));
        root.RowStyles.Add(new(SizeType.Absolute, 210)); root.RowStyles.Add(new(SizeType.Absolute, 51)); root.RowStyles.Add(new(SizeType.Absolute, 42));
        root.RowStyles.Add(new(SizeType.Percent, 100)); root.RowStyles.Add(new(SizeType.Absolute, 58));
        var header = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1 };
        header.ColumnStyles.Add(new(SizeType.Percent, 100)); header.ColumnStyles.Add(new(SizeType.Absolute, 425));
        header.RowStyles.Add(new(SizeType.Percent, 100));
        var title = new Label { Text = embedded ? "◈  流量哨兵  /  实时网络监控" : "◈  流量哨兵 v" + Program.AppVersion + "   /   NETWORK SENTINEL", Font = Theme.Font(17, FontStyle.Bold), AutoSize = false, AutoEllipsis = true, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft };
        header.Controls.Add(title, 0, 0);
        var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, Padding = new(0, 10, 0, 0), WrapContents = false };
        actions.Controls.Add(Theme.Button(embedded ? "返回总览" : "退出", (_, _) => { if (embedded) HomeRequested?.Invoke(); else Exit(); })); actions.Controls.Add(Theme.Button(embedded ? "预警设置" : "预警 / 常驻", (_, _) => OpenSettings(), true));
        actions.Controls.Add(Theme.Button("导出 CSV", (_, _) => Export())); actions.Controls.Add(Theme.Button("日志目录", (_, _) => OpenFolder()));
        header.Controls.Add(actions, 1, 0); root.Controls.Add(header, 0, 0);
        var strip = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2 };
        strip.ColumnStyles.Add(new(SizeType.Percent, 100)); strip.ColumnStyles.Add(new(SizeType.Absolute, 260));
        status.Dock = DockStyle.Fill; status.ForeColor = Theme.Muted; status.TextAlign = ContentAlignment.MiddleLeft;
        adapterSelect.Dock = DockStyle.Fill; adapterSelect.Margin = new(4, 7, 4, 5); strip.Controls.Add(status, 0, 0); strip.Controls.Add(adapterSelect, 1, 0); root.Controls.Add(strip, 0, 1);
        var cards = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 4, RowCount = 1, Padding = new(0, 3, 0, 10) };
        foreach (var card in new[] { download, upload, totalDown, totalUp }) { cards.ColumnStyles.Add(new(SizeType.Percent, 25)); card.Dock = DockStyle.Fill; card.Margin = new(0, 0, 12, 0); cards.Controls.Add(card); }
        totalUp.Margin = new(0); root.Controls.Add(cards, 0, 2); root.Controls.Add(chart, 0, 3);
        var leaders = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Padding = new(0, 5, 0, 0) };
        leaders.ColumnStyles.Add(new(SizeType.Percent, 50)); leaders.ColumnStyles.Add(new(SizeType.Percent, 50));
        foreach (var label in new[] { topDown, topUp }) { label.Dock = DockStyle.Fill; label.TextAlign = ContentAlignment.MiddleLeft; label.AutoEllipsis = true; label.Font = Theme.Font(10, FontStyle.Bold); }
        topDown.ForeColor = Theme.Down; topUp.ForeColor = Theme.Up; leaders.Controls.Add(topDown, 0, 0); leaders.Controls.Add(topUp, 1, 0); root.Controls.Add(leaders, 0, 4);
        var toolbar = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, Padding = new(0, 2, 0, 0) };
        toolbar.Controls.Add(Theme.Button("↓ 下载优先", (_, _) => { sortUp = false; RefreshTables(); })); toolbar.Controls.Add(Theme.Button("↑ 上传优先", (_, _) => { sortUp = true; RefreshTables(); }));
        filter.Margin = new(10, 6, 8, 0); toolbar.Controls.Add(filter);
        if (!Program.IsAdmin && !smoke) toolbar.Controls.Add(Theme.Button("启用进程归因（管理员）", (_, _) => Program.Elevate(), true));
        toolbar.Controls.Add(Theme.Button("连接 / VPN 分析", (_, _) => OpenFlowAnalysis(), true));
        toolbar.Controls.Add(Theme.Button("上传限速", (_, _) => OpenUploadLimit(), true));
        toolbar.Controls.Add(Theme.Button("清零累计", (_, _) => ResetTotals())); root.Controls.Add(toolbar, 0, 5);
        AddTab("实时进程 · 最近采样", liveGrid); AddTab("应用累计 · 自动保存", appGrid); AddTab("预警记录", alertGrid);
        Theme.Column(liveGrid, "进程 / PID", 150); Theme.Column(liveGrid, "↓ 下载速率", 95); Theme.Column(liveGrid, "↑ 上传速率", 95);
        Theme.Column(liveGrid, "↓ 本进程累计", 100); Theme.Column(liveGrid, "↑ 本进程累计", 100); Theme.Column(liveGrid, "最近对端 IP", 125);
        Theme.Column(appGrid, "应用名称", 150); Theme.Column(appGrid, "↓ 累计下载", 100); Theme.Column(appGrid, "↑ 累计上传", 100); Theme.Column(appGrid, "最近活动", 125); Theme.Column(appGrid, "程序路径", 230);
        Theme.Column(alertGrid, "时间", 140); Theme.Column(alertGrid, "方向", 60); Theme.Column(alertGrid, "状态", 60); Theme.Column(alertGrid, "速率 / 阈值", 180); Theme.Column(alertGrid, "当时主要来源（ETW 近一秒）", 340);
        liveGrid.CellDoubleClick += (_, e) => { if (e.RowIndex >= 0 && liveGrid.Rows[e.RowIndex].Tag is LiveUsage item) new FlowAnalysis(collector, item).Show(this); };
        appGrid.CellDoubleClick += (_, e) => { if (e.RowIndex >= 0) OpenFlowAnalysis(); };
        root.Controls.Add(tabs, 0, 6);
        period.Dock = DockStyle.Fill; period.ForeColor = Theme.Muted; period.Font = Theme.Font(8.5f); period.TextAlign = ContentAlignment.MiddleLeft; root.Controls.Add(period, 0, 7);
        Controls.Add(root);
        void AddTab(string text, Control grid) { var page = new TabPage(text) { BackColor = Theme.Panel, Padding = new(1) }; page.Controls.Add(grid); tabs.TabPages.Add(page); }
    }
    void PopulateAdapters()
    {
        var selection = settings.AdapterId;
        adapterSelect.Items.Clear(); adapterSelect.Items.Add(new AdapterChoice("", "自动：默认路由网卡（推荐）"));
        try { foreach (var nic in AdapterSampler.Interfaces()) adapterSelect.Items.Add(new AdapterChoice(nic.Id, nic.Name)); } catch { }
        int selected = 0;
        for (int i = 0; i < adapterSelect.Items.Count; i++) if (((AdapterChoice)adapterSelect.Items[i]!).Id == selection) selected = i;
        // Preserve a missing selection: don't silently merge a different interface into its totals.
        if (selection.Length > 0 && selected == 0) { adapterSelect.Items.Add(new AdapterChoice(selection, "原网卡当前不可用")); selected = adapterSelect.Items.Count - 1; }
        adapterSelect.SelectedIndex = selected;
    }
    void OpenFlowAnalysis()
    {
        LiveUsage? item = null;
        if (tabs.SelectedIndex == 0) item = liveGrid.CurrentRow?.Tag as LiveUsage;
        else if (tabs.SelectedIndex == 1 && appGrid.CurrentRow?.Tag is AppUsage app)
        {
            var candidates = live.Where(p => app.Path.Length > 0 ? p.Path.Equals(app.Path, StringComparison.OrdinalIgnoreCase) : p.Name == app.Name).ToList();
            if (candidates.Count == 1) item = candidates[0];
            else if (candidates.Count > 1) { MessageBox.Show(this, "该应用有多个进程实例，请切到实时进程页选择具体 PID 后分析。", "选择进程实例"); return; }
        }
        if (item == null) { MessageBox.Show(this, "请在实时进程页选择一个进程，或选择本次采集中有唯一进程实例的累计应用。旧版累计数据无法追溯连接。", "连接分析"); return; }
        new FlowAnalysis(collector, item).Show(this);
    }
    void OpenUploadLimit()
    {
        string? path = tabs.SelectedIndex == 0 ? (liveGrid.CurrentRow?.Tag as LiveUsage)?.Path : tabs.SelectedIndex == 1 ? (appGrid.CurrentRow?.Tag as AppUsage)?.Path : null;
        new UploadLimitWindow(path).Show(this);
    }
    void Begin()
    {
        if (begun) return; begun = true;
        adapters.Sample(settings.AdapterId); previousTime = elapsed.Elapsed.TotalSeconds;
        if (!smoke) collector.Start();
        timer.Tick += (_, _) => Tick(); timer.Start(); RefreshTables();
        if (startHidden && !embedded) Hide();
        if (smoke && !embedded)
        {
            var finish = new System.Windows.Forms.Timer { Interval = 2400 };
            finish.Tick += (_, _) =>
            {
                finish.Stop();
                using (var limits = new UploadLimitWindow(@"C:\Example\uploader.exe", true))
                { limits.Show(this); limits.Update(); using var bitmap = new Bitmap(limits.Width, limits.Height); limits.DrawToBitmap(bitmap, new Rectangle(Point.Empty, limits.Size)); bitmap.Save(Path.Combine(AppContext.BaseDirectory, "upload-limit-smoke.png")); limits.Close(); }
                using (var detail = new TrafficCollector())
                {
                    var ip = System.Net.IPAddress.Loopback;
                    detail.NewProcess(int.MaxValue, "proxy-demo.exe");
                    detail.Record(int.MaxValue, 3000, false, ip, ip, 1080, 50001);
                    detail.Record(int.MaxValue, 3200, true, System.Net.IPAddress.Parse("192.0.2.1"), ip, 51000, 443);
                    detail.NewProcess(int.MaxValue - 1, "browser-demo.exe");
                    detail.Record(int.MaxValue - 1, 3000, true, ip, ip, 50001, 1080);
                    var demo = detail.Sample(1, new SavedState()).Single();
                    using var analysis = new FlowAnalysis(detail, demo);
                    analysis.Text += " · 模拟数据界面验证"; analysis.Show(this); analysis.Update();
                    using var image = new Bitmap(analysis.Width, analysis.Height);
                    analysis.DrawToBitmap(image, new Rectangle(Point.Empty, analysis.Size));
                    image.Save(Path.Combine(AppContext.BaseDirectory, "flow-analysis-smoke.png")); analysis.Close();
                }
                using (var bmp = new Bitmap(Width, Height)) { DrawToBitmap(bmp, new Rectangle(Point.Empty, Size)); bmp.Save(Path.Combine(AppContext.BaseDirectory, "dashboard-smoke.png")); }
                using (var dialog = new SettingsDialog(settings, embedded))
                using (var bmp = new Bitmap(dialog.Width, dialog.Height))
                { dialog.Show(this); dialog.Update(); dialog.DrawToBitmap(bmp, new Rectangle(Point.Empty, dialog.Size)); bmp.Save(Path.Combine(AppContext.BaseDirectory, "settings-smoke.png")); dialog.Close(); }
                finish.Dispose(); Exit();
            };
            finish.Start();
        }
    }
    void Tick()
    {
        SamplingTicks++;
        double now = elapsed.Elapsed.TotalSeconds, seconds = Math.Max(.1, now - previousTime); previousTime = now;
        try
        {
            var sample = adapters.Sample(settings.AdapterId);
            downRate = sample.down / seconds; upRate = sample.up / seconds;
            logDown += sample.down; logUp += sample.up; peakDown = Math.Max(peakDown, downRate); peakUp = Math.Max(peakUp, upRate);
            saved.AdapterDownload += sample.down; saved.AdapterUpload += sample.up;
            live = collector.Sample(seconds, saved);
            // A resume gap cannot prove continuous high traffic. Restart sustained-threshold timing.
            if (seconds > 5) { downTracker.Reset(); upTracker.Reset(); }
            else if (sample.valid)
            {
                CheckAlert(false, downTracker.Step(downRate, settings.DownloadMiB * 1048576, seconds, settings.SustainSeconds, settings.CooldownSeconds, DateTime.Now));
                CheckAlert(true, upTracker.Step(upRate, settings.UploadMiB * 1048576, seconds, settings.SustainSeconds, settings.CooldownSeconds, DateTime.Now));
            }
            else { downTracker.Reset(); upTracker.Reset(); }
            download.Value = sample.valid ? Units.Rate(downRate) : "无连接"; upload.Value = sample.valid ? Units.Rate(upRate) : "无连接";
            download.Detail = $"阈值 {settings.DownloadMiB:0.##} MiB/s · 持续 {settings.SustainSeconds}s";
            upload.Detail = $"阈值 {settings.UploadMiB:0.##} MiB/s · 持续 {settings.SustainSeconds}s";
            totalDown.Value = Units.Bytes(saved.AdapterDownload); totalUp.Value = Units.Bytes(saved.AdapterUpload);
            totalDown.Detail = totalUp.Detail = $"自 {saved.Since:MM-dd HH:mm} 起 · 跨重启保留";
            foreach (var card in new[] { download, upload, totalDown, totalUp }) card.Invalidate();
            chart.Add(downRate, upRate);
            status.Text = smoke ? "● 界面验证模式 · 网卡真实采样 · 未启用 ETW" : "● " + collector.Status;
            status.ForeColor = collector.Running ? Theme.Down : Theme.Warn;
            if (collector.LostEvents > 0) status.Text += $" · 丢失 {collector.LostEvents} 事件，归因可能少计";
            period.Text = $"{adapters.Status}  |  统计起点 {saved.Since:yyyy-MM-dd HH:mm:ss}  |  当前按{(sortUp ? "上传" : "下载")}排序\n" +
                (storage.Error != null ? "⚠ " + storage.Error : "网卡总量与 ETW 进程用量口径不同；进程榜含局域网、不含回环。网卡选择不筛选进程榜。VPN / 多网卡可能重复计量。双击进程分析连接。");
            if (!Visible && tray != null) tray.Text = ("流量哨兵 ↓" + Units.Rate(downRate) + " ↑" + Units.Rate(upRate))[..Math.Min(63, ("流量哨兵 ↓" + Units.Rate(downRate) + " ↑" + Units.Rate(upRate)).Length)];
            if (Visible) RefreshTables();
            if (now - lastLog >= 5)
            {
                storage.Append("traffic", new { Time = DateTime.Now, IntervalSeconds = now - lastLog, Adapter = settings.AdapterId,
                    DownloadBytes = logDown, UploadBytes = logUp, AverageDownloadRate = logDown / (now - lastLog), AverageUploadRate = logUp / (now - lastLog), PeakDownloadRate = peakDown, PeakUploadRate = peakUp,
                    TotalDownload = saved.AdapterDownload, TotalUpload = saved.AdapterUpload, AttributionRunning = collector.Running, LostEvents = collector.LostEvents,
                    TopDownload = live.OrderByDescending(p => p.DownRate).Take(3), TopUpload = live.OrderByDescending(p => p.UpRate).Take(3) });
                lastLog = now; logDown = logUp = 0; peakDown = peakUp = 0;
            }
            if (now - lastSave >= 10) { storage.Save("totals.json", saved); lastSave = now; }
            if (lastDate != DateTime.Today) { lastDate = DateTime.Today; storage.Prune(settings.RetentionDays); }
        }
        catch (Exception ex) { status.Text = "采样异常：" + ex.Message; status.ForeColor = Theme.Warn; storage.Append("errors", new { Time = DateTime.Now, ex.Message }); }
    }
    void CheckAlert(bool up, string? state)
    {
        if (state == null) return;
        string culprits = collector.Running ? string.Join("；", (up ? live.OrderByDescending(p => p.UpRate) : live.OrderByDescending(p => p.DownRate)).Where(p => (up ? p.UpRate : p.DownRate) > 0).Take(3).Select(p => $"{p.Name} [{p.Pid}] {Units.Rate(up ? p.UpRate : p.DownRate)}")) : "进程归因不可用（需要管理员权限）";
        if (culprits.Length == 0) culprits = "暂无可归因事件（ETW 可能延迟）";
        var item = new AlertRecord(DateTime.Now, up ? "上传" : "下载", state, up ? upRate : downRate, (up ? settings.UploadMiB : settings.DownloadMiB) * 1048576, culprits);
        alerts.Insert(0, item); if (alerts.Count > 1000) alerts.RemoveAt(alerts.Count - 1);
        storage.Append("alerts", item);
        if (settings.Notifications && state == "超限" && !smoke)
        {
            Notification?.Invoke($"{item.Direction}流量超限 · {Units.Rate(item.Rate)}", culprits);
            tray?.ShowBalloonTip(6000, $"{item.Direction}流量超限 · {Units.Rate(item.Rate)}", culprits[..Math.Min(230, culprits.Length)], ToolTipIcon.Warning);
        }
    }
    void RefreshTables()
    {
        var query = filter.Text.Trim();
        bool Matches(string s) => query.Length == 0 || s.Contains(query, StringComparison.OrdinalIgnoreCase);
        // Avoid destroying row selection while the user is reading a different tab.
        if (tabs.SelectedIndex == 0 || initializing)
        {
            var ordered = (sortUp ? live.OrderByDescending(p => p.UpRate).ThenByDescending(p => p.Up) : live.OrderByDescending(p => p.DownRate).ThenByDescending(p => p.Down))
                .Where(p => Matches(p.Name + " " + p.Pid + " " + p.Path)).Take(300).ToList();
            UpdateGrid(liveGrid, ordered.Select(p => (new object[] { p.Name + "  [" + p.Pid + "]", Units.Rate(p.DownRate), Units.Rate(p.UpRate), Units.Bytes(p.Down), Units.Bytes(p.Up), p.Remote }, (object)p)).ToList());
        }
        if (tabs.SelectedIndex == 1 || initializing)
        {
            var ordered = (sortUp ? saved.Apps.Values.OrderByDescending(p => p.Upload) : saved.Apps.Values.OrderByDescending(p => p.Download))
                .Where(p => Matches(p.Name + " " + p.Path)).Take(500);
            UpdateGrid(appGrid, ordered.Select(p => (new object[] { p.Name, Units.Bytes(p.Download), Units.Bytes(p.Upload), p.LastSeen.ToString("MM-dd HH:mm:ss"), p.Path.Length == 0 ? "路径不可访问 / 已退出" : p.Path }, (object)p)).ToList());
        }
        if (tabs.SelectedIndex == 2 || initializing)
            UpdateGrid(alertGrid, alerts.Where(p => Matches(p.Culprits + p.Direction + p.State)).Select(p => (new object[] { p.Time.ToString("MM-dd HH:mm:ss"), p.Direction, p.State, Units.Rate(p.Rate) + " / " + Units.Rate(p.Threshold), p.Culprits }, (object)p)).ToList());
        var d = saved.Apps.Values.MaxBy(p => p.Download); var u = saved.Apps.Values.MaxBy(p => p.Upload);
        topDown.Text = "↓ 累计下载元凶   " + (d == null || d.Download == 0 ? "等待进程采集" : d.Name + "   " + Units.Bytes(d.Download));
        topUp.Text = "↑ 累计上传元凶   " + (u == null || u.Upload == 0 ? "等待进程采集" : u.Name + "   " + Units.Bytes(u.Upload));
    }
    static void UpdateGrid(DataGridView grid, List<(object[] cells, object item)> rows)
    {
        int scroll = grid.FirstDisplayedScrollingRowIndex;
        while (grid.Rows.Count > rows.Count) grid.Rows.RemoveAt(grid.Rows.Count - 1);
        for (int i = 0; i < rows.Count; i++)
        {
            if (i >= grid.Rows.Count) grid.Rows.Add(rows[i].cells);
            else for (int j = 0; j < rows[i].cells.Length; j++) grid.Rows[i].Cells[j].Value = rows[i].cells[j];
            grid.Rows[i].Tag = rows[i].item;
        }
        if (scroll >= 0 && scroll < grid.Rows.Count) grid.FirstDisplayedScrollingRowIndex = scroll;
    }
    void ChangeAdapter()
    {
        if (initializing || adapterSelect.SelectedItem is not AdapterChoice choice) return;
        settings.AdapterId = choice.Id; adapters.Reset(); downTracker.Reset(); upTracker.Reset(); storage.Save("settings.json", settings);
        storage.Append("events", new { Time = DateTime.Now, Event = "切换网卡", Adapter = choice.Label });
    }
    public void OpenSettings()
    {
        using var dialog = new SettingsDialog(settings);
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        settings = dialog.Result; storage.Save("settings.json", settings); downTracker.Reset(); upTracker.Reset(); storage.Prune(settings.RetentionDays);
    }
    void Export()
    {
        using var dialog = new SaveFileDialog { Filter = "CSV 表格|*.csv", FileName = $"流量哨兵-{(tabs.SelectedIndex == 2 ? "预警" : tabs.SelectedIndex == 1 ? "应用累计" : "实时进程")}-{DateTime.Now:yyyyMMdd-HHmmss}.csv" };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        try
        {
            var lines = new List<string>();
            if (tabs.SelectedIndex == 2)
            {
                lines.Add("时间,方向,状态,速率_Bps,阈值_Bps,主要来源");
                lines.AddRange(alerts.Select(a => string.Join(",", new[] { a.Time.ToString("O"), a.Direction, a.State, a.Rate.ToString(System.Globalization.CultureInfo.InvariantCulture), a.Threshold.ToString(System.Globalization.CultureInfo.InvariantCulture), a.Culprits }.Select(Units.Csv))));
            }
            else if (tabs.SelectedIndex == 1)
            {
                lines.Add("应用名称,程序路径,累计下载_Bytes,累计上传_Bytes,最近活动");
                lines.AddRange(saved.Apps.Values.OrderByDescending(p => sortUp ? p.Upload : p.Download).Select(a => string.Join(",", new[] { a.Name, a.Path, a.Download.ToString(), a.Upload.ToString(), a.LastSeen.ToString("O") }.Select(Units.Csv))));
            }
            else
            {
                lines.Add("进程,PID,程序路径,下载_Bps,上传_Bps,本进程下载_Bytes,本进程上传_Bytes,最近对端IP");
                lines.AddRange(live.OrderByDescending(p => sortUp ? p.UpRate : p.DownRate).Select(a => string.Join(",", new[] { a.Name, a.Pid.ToString(), a.Path, a.DownRate.ToString(System.Globalization.CultureInfo.InvariantCulture), a.UpRate.ToString(System.Globalization.CultureInfo.InvariantCulture), a.Down.ToString(), a.Up.ToString(), a.Remote }.Select(Units.Csv))));
            }
            File.WriteAllLines(dialog.FileName, lines, new UTF8Encoding(true)); MessageBox.Show(this, "已导出：" + dialog.FileName, "导出完成");
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "导出失败"); }
    }
    void ResetTotals()
    {
        if (MessageBox.Show(this, "清零网卡累计和应用累计排行？历史预警和日志仍保留。本进程累计不受影响。", "清零累计", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        // Drain first so pre-reset events cannot leak into the new accounting period.
        collector.Sample(1, saved);
        saved = new SavedState(); storage.Save("totals.json", saved); storage.Append("events", new { Time = DateTime.Now, Event = "用户清零累计" }); RefreshTables();
    }
    void OpenFolder() => Process.Start(new ProcessStartInfo("explorer.exe", storage.Root) { UseShellExecute = true });
    void Restore() { Show(); WindowState = FormWindowState.Normal; Activate(); }
    void OnClosing(object? sender, FormClosingEventArgs e)
    {
        if (!exiting && e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true; Hide();
            if (!hiddenTip) { hiddenTip = true; tray?.ShowBalloonTip(3000, "监控持续运行", "已常驻系统托盘。双击图标打开；右键可退出监控。", ToolTipIcon.Info); }
        }
        else Shutdown();
    }
    void Exit() { exiting = true; Close(); }
    bool shutDown;
    void Shutdown()
    {
        if (shutDown) return; shutDown = true;
        timer.Stop(); collector.Dispose(); collector.Sample(1, saved);
        storage.Save("totals.json", saved); storage.Save("settings.json", settings); if (tray != null) { tray.Visible = false; tray.Dispose(); }
    }
    protected override void Dispose(bool disposing) { if (disposing) { Shutdown(); timer.Dispose(); Icon?.Dispose(); } base.Dispose(disposing); }
    internal static Icon CreateIcon()
    {
        using var bmp = new Bitmap(32, 32); using var g = Graphics.FromImage(bmp); g.Clear(Theme.Bg);
        using var d = new Pen(Theme.Down, 3); using var u = new Pen(Theme.Up, 3);
        g.DrawLine(d, 10, 5, 10, 25); g.DrawLine(d, 4, 18, 10, 25); g.DrawLine(d, 16, 18, 10, 25);
        g.DrawLine(u, 23, 27, 23, 7); g.DrawLine(u, 17, 14, 23, 7); g.DrawLine(u, 29, 14, 23, 7);
        var handle = bmp.GetHicon(); try { return (Icon)Icon.FromHandle(handle).Clone(); } finally { DestroyIcon(handle); }
    }
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr icon);
    sealed record AdapterChoice(string Id, string Label) { public override string ToString() => Label; }
}
