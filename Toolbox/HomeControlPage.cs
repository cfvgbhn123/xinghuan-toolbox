using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;

namespace OrbitToolbox;

internal sealed class HomeControlPage : UserControl
{
    readonly string folder;
    readonly Action showToolbox;
    readonly HomeConnectionStore store;
    readonly TabControl mainTabs = new() { Dock = DockStyle.Fill, Font = Ui.Font() };
    TabPage? haTab;
    Button? haConnect, haRead;
    HomeConnection? savedConnection;
    int connectionVersion;
    bool bindingConnection;
    readonly CancellationTokenSource lifetime = new();
    readonly TextBox address = new() { PlaceholderText = "http://homeassistant.local:8123", Dock = DockStyle.Fill };
    readonly TextBox token = new() { UseSystemPasswordChar = true, Dock = DockStyle.Fill };
    readonly Label status = Ui.Label("用于空调和其他已接入 Home Assistant 的设备。填写连接信息后即可读取。", 9, Ui.Muted);
    readonly Label detail = Ui.Label("选中设备后显示它实际支持的操作。", 10, Ui.Text);
    readonly DataGridView devices = new() { Dock = DockStyle.Fill, ReadOnly = true, AllowUserToAddRows = false, AllowUserToDeleteRows = false, AllowUserToResizeRows = false, MultiSelect = false, SelectionMode = DataGridViewSelectionMode.FullRowSelect, AutoGenerateColumns = false, RowHeadersVisible = false, BackgroundColor = Ui.Bg, BorderStyle = BorderStyle.None, EnableHeadersVisualStyles = false };
    readonly FlowLayoutPanel actions = new() { Dock = DockStyle.Fill, AutoScroll = true, WrapContents = true, Padding = new(0, 8, 0, 0) };
    readonly ComboBox filter = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 135 };
    readonly TextBox search = new() { PlaceholderText = "搜索设备名称", Width = 220 };
    readonly List<Control> connectionControls = [];
    readonly System.Windows.Forms.Timer refresh = new() { Interval = 10000 };
    readonly ComboBox interfaces = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 360 };
    readonly NumericUpDown port = new() { Minimum = 1024, Maximum = 65535, Value = 18971, Width = 100 };
    readonly TextBox bridgeToken = new() { ReadOnly = true, UseSystemPasswordChar = true, Width = 620 };
    readonly Label bridgeStatus = Ui.Label("电脑控制桥已关闭。不会自动开放端口或修改防火墙。", 10, Ui.Muted);
    readonly Button bridgeToggle;
    readonly Button export;
    HomeAssistantClient? client;
    PcControlBridge? bridge;
    List<HomeEntity> entities = [];
    HashSet<string> services = [];
    bool busy, online, released;
    internal bool BridgeRunning => bridge?.IsRunning == true;
    internal int EntityCount => devices.Rows.Count;
    internal string[] PrimaryTabs => mainTabs.TabPages.Cast<TabPage>().Select(t => t.Text).ToArray();
    internal string SelectedPrimaryTab => mainTabs.SelectedTab?.Text ?? "";
    internal bool HasSavedHaConnection => savedConnection != null;

    public HomeControlPage(string folder, Action showToolbox)
    {
        this.folder = folder; this.showToolbox = showToolbox;
        store = new HomeConnectionStore(Path.Combine(folder, "home"));
        BackColor = Ui.Bg; ForeColor = Ui.Text; Font = Ui.Font(); Padding = new(18);
        var title = Ui.Label("家电控制台", 19, Ui.Text, true); title.Dock = DockStyle.Top; title.Height = 42;
        var note = Ui.Label("查看净化器状态、调节空调、遥控客厅电视；更多设备可使用 HA 辅助控制。", 10, Ui.Muted); note.Dock = DockStyle.Top; note.Height = 34;
        var lan = new TabPage("净化器") { BackColor = Ui.Bg };
        lan.Controls.Add(new MiioLanPage(folder) { Dock = DockStyle.Fill });
        var television = new TabPage("客厅电视") { BackColor = Ui.Bg };
        television.Controls.Add(new MiTvLanPage(folder) { Dock = DockStyle.Fill });
        var appliance = new TabPage("HA 辅助控制") { BackColor = Ui.Bg, Padding = new(14) }; haTab = appliance;
        var advanced = new TabPage("高级设置") { BackColor = Ui.Bg, Padding = new(10) };
        var advancedTabs = new TabControl { Dock = DockStyle.Fill, Font = Ui.Font() };
        var pc = new TabPage("电脑控制桥") { BackColor = Ui.Bg };
        var mijia = new TabPage("手机接入研究") { BackColor = Ui.Bg };
        advancedTabs.TabPages.AddRange([pc, mijia]); advanced.Controls.Add(advancedTabs);
        mainTabs.TabPages.AddRange([lan, television, appliance, advanced]);
        AddAirConditionerPage(new XiaomiCloudPage(folder));
        Controls.Add(mainTabs); Controls.Add(note); Controls.Add(title);
        BuildAppliances(appliance);
        bridgeToggle = HomeUi.Button("启用电脑控制桥", ToggleBridge, true); bridgeToggle.Width = 165;
        export = HomeUi.Button("导出 HA 配置", ExportBridge); export.Width = 145; export.Enabled = false;
        BuildPc(pc); BuildMijia(mijia); StyleInputs(this);
        try
        {
            var saved = store.Load();
            if (saved != null) { savedConnection = saved; address.Text = saved.BaseUrl; token.Text = saved.Token; status.Text = "已载入加密保存的 HA 连接。点击“重新连接”，无需重复填写访问令牌。"; }
        }
        catch (Exception) { status.Text = "连接配置读取失败，请重新填写；原文件没有被覆盖。"; }
        address.TextChanged += (_, _) => ConnectionEdited(); token.TextChanged += (_, _) => ConnectionEdited();
        SetBusy();
        refresh.Tick += async (_, _) => { if (Visible && haTab?.Visible == true && FindForm()?.Visible == true && online && !busy) await Run(RefreshAsync); };
        refresh.Start();
    }
    void BuildAppliances(TabPage tab)
    {
        tab.AutoScroll = true;
        var layout = new TableLayoutPanel { Dock = DockStyle.Top, ColumnCount = 1, RowCount = 5, MinimumSize = new(600, 640), Height = 640 };
        tab.SizeChanged += (_, _) => layout.Height = Math.Max(640, tab.ClientSize.Height - tab.Padding.Vertical);
        layout.RowStyles.Add(new(SizeType.Absolute, 158)); layout.RowStyles.Add(new(SizeType.Absolute, 42));
        layout.RowStyles.Add(new(SizeType.Percent, 100)); layout.RowStyles.Add(new(SizeType.Absolute, 40)); layout.RowStyles.Add(new(SizeType.Absolute, 185));
        var config = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 4 };
        config.ColumnStyles.Add(new(SizeType.Absolute, 110)); config.ColumnStyles.Add(new(SizeType.Percent, 100));
        config.RowStyles.Add(new(SizeType.Absolute, 34)); config.RowStyles.Add(new(SizeType.Absolute, 34)); config.RowStyles.Add(new(SizeType.Absolute, 46)); config.RowStyles.Add(new(SizeType.Percent, 100));
        config.Controls.Add(Ui.Label("HA 地址", 10), 0, 0); config.Controls.Add(address, 1, 0);
        config.Controls.Add(Ui.Label("访问令牌", 10), 0, 1); config.Controls.Add(token, 1, 1);
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, Padding = new(0, 5, 0, 0) };
        var connect = HomeUi.Button("连接并保存", () => _ = Run(ConnectAsync), true); connect.Width = 145; haConnect = connect;
        var read = HomeUi.Button("刷新状态", () => _ = Run(RefreshAsync)); haRead = read;
        var clear = HomeUi.Button("清除本机连接", ClearConnection); clear.Width = 145;
        var help = HomeUi.Button("接入步骤", () => OpenHelp());
        buttons.Controls.AddRange([connect, read, clear, help]); config.Controls.Add(buttons, 1, 2);
        status.Dock = DockStyle.Fill; config.Controls.Add(status, 0, 3); config.SetColumnSpan(status, 2);
        connectionControls.AddRange([address, token, connect, read, clear]); layout.Controls.Add(config, 0, 0);
        var filters = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, Padding = new(0, 6, 0, 0) };
        filter.Items.AddRange(["全部设备", "空调", "净化器 / 风扇", "电视 / 媒体", "开关 / 灯"]); filter.SelectedIndex = 0;
        filter.SelectedIndexChanged += (_, _) => Populate(); search.TextChanged += (_, _) => Populate(); filters.Controls.AddRange([filter, search]); layout.Controls.Add(filters, 0, 1);
        devices.ColumnHeadersDefaultCellStyle = new() { BackColor = Ui.Side, ForeColor = Ui.Text, Font = Ui.Font(9, FontStyle.Bold) };
        devices.DefaultCellStyle = new() { BackColor = Ui.Card, ForeColor = Ui.Text, SelectionBackColor = Color.FromArgb(35, 72, 89), SelectionForeColor = Ui.Text, Font = Ui.Font(9) };
        devices.GridColor = Ui.Border; devices.RowTemplate.Height = 34; devices.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
        devices.Columns.Add(new DataGridViewTextBoxColumn { Name = "name", HeaderText = "设备", FillWeight = 140 });
        devices.Columns.Add(new DataGridViewTextBoxColumn { Name = "kind", HeaderText = "类型", FillWeight = 70 });
        devices.Columns.Add(new DataGridViewTextBoxColumn { Name = "state", HeaderText = "状态", FillWeight = 70 });
        devices.Columns.Add(new DataGridViewTextBoxColumn { Name = "entity", HeaderText = "实体标识", FillWeight = 150 });
        devices.SelectionChanged += (_, _) => Selection(); layout.Controls.Add(devices, 0, 2);
        detail.Dock = DockStyle.Fill; layout.Controls.Add(detail, 0, 3); layout.Controls.Add(actions, 0, 4); tab.Controls.Add(layout);
    }
    static string Kind(HomeEntity e) => e.Domain switch { "climate" => "空调", "fan" => "净化器 / 风扇", "media_player" => "电视 / 媒体", "switch" => "开关", "light" => "灯", _ => e.Domain };
    static string StateText(string s) => s switch { "off" => "关闭", "on" => "开启", "unavailable" => "离线", "unknown" => "未知", "cool" => "制冷", "heat" => "制热", "dry" => "除湿", "fan_only" => "送风", "auto" => "自动", "playing" => "播放中", "paused" => "已暂停", "idle" => "待机", _ => s };
    void Populate()
    {
        string? selected = (devices.CurrentRow?.Tag as HomeEntity)?.EntityId;
        devices.Rows.Clear();
        foreach (var e in entities.Where(e => e.Domain is "climate" or "fan" or "media_player" or "switch" or "light").Where(e => filter.SelectedIndex switch { 1 => e.Domain == "climate", 2 => e.Domain == "fan", 3 => e.Domain == "media_player", 4 => e.Domain is "switch" or "light", _ => true }).Where(e => (e.Name + e.EntityId).Contains(search.Text.Trim(), StringComparison.OrdinalIgnoreCase)))
        {
            int n = devices.Rows.Add(e.Name, Kind(e), StateText(e.State), e.EntityId); devices.Rows[n].Tag = e;
            if (e.EntityId == selected) { devices.ClearSelection(); devices.Rows[n].Selected = true; devices.CurrentCell = devices.Rows[n].Cells[0]; }
        }
        Selection();
    }
    void ConnectionEdited()
    {
        if (bindingConnection || released) return;
        connectionVersion++; client?.Dispose(); client = null; online = false;
        entities.Clear(); services.Clear(); Populate();
        status.Text = "连接信息已修改。点击连接后读取设备；访问令牌会加密保存在本机。";
        SetBusy();
    }
    async Task ConnectAsync()
    {
        int version = connectionVersion;
        var connection = new HomeConnection(address.Text.Trim(), token.Text.Trim());
        var pending = new HomeAssistantClient(connection);
        client?.Dispose(); client = null; online = false; entities.Clear(); services.Clear(); Populate();
        status.Text = "正在连接 Home Assistant…";
        try
        {
            var nextEntities = await pending.GetEntitiesAsync(lifetime.Token);
            var nextServices = await pending.GetServicesAsync(lifetime.Token);
            if (released || IsDisposed || version != connectionVersion) return;
            store.Save(connection); savedConnection = connection;
            client = pending; entities = nextEntities; services = nextServices; online = true; connectionVersion++;
            status.Text = $"已连接 · {entities.Count} 个实体 · {DateTime.Now:HH:mm:ss} 读取；此页可见时每 10 秒刷新。"; Populate();
        }
        finally { if (!ReferenceEquals(client, pending)) pending.Dispose(); }
    }
    async Task RefreshAsync()
    {
        var current = client; int version = connectionVersion;
        if (current == null) throw new HomeClientException("请先连接 Home Assistant。");
        var next = await current.GetEntitiesAsync(lifetime.Token);
        if (released || IsDisposed || version != connectionVersion || !ReferenceEquals(client, current)) return;
        entities = next; online = true; Populate();
        status.Text = $"状态读取于 {DateTime.Now:HH:mm:ss} · {entities.Count} 个实体 · 此页可见时每 10 秒刷新。";
    }
    async Task Run(Func<Task> work)
    {
        if (busy || released || IsDisposed) return;
        int version = connectionVersion; busy = true; SetBusy();
        try { await work(); }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (!released && !IsDisposed && version == connectionVersion)
            {
                online = false;
                status.Text = ex is HomeClientException ? ex.Message : "操作失败，请检查连接、设备状态及 Home Assistant。";
            }
        }
        finally { busy = false; if (!released && !IsDisposed) { SetBusy(); Selection(); } }
    }
    void SetBusy()
    {
        foreach (var c in connectionControls) c.Enabled = !busy;
        if (haRead != null) haRead.Enabled = !busy && client != null;
        if (haConnect != null) haConnect.Text = savedConnection != null && address.Text.Trim().TrimEnd('/') == savedConnection.BaseUrl.TrimEnd('/') && token.Text.Trim() == savedConnection.Token ? "重新连接" : "连接并保存";
        actions.Enabled = !busy && online;
    }
    void ClearConnection()
    {
        try
        {
            store.Clear(); connectionVersion++; client?.Dispose(); client = null; online = false; savedConnection = null;
            entities.Clear(); services.Clear(); bindingConnection = true;
            try { token.Clear(); } finally { bindingConnection = false; }
            Populate(); SetBusy(); status.Text = "已清除本机保存的 HA 连接。";
        }
        catch { status.Text = "未能清除连接配置，请检查本机文件权限。"; }
    }
    bool Supports(HomeEntity e, string service) => services.Contains(e.Domain + "." + service);
    void Selection()
    {
        foreach (Control c in actions.Controls.Cast<Control>().ToArray()) c.Dispose(); actions.Controls.Clear();
        if (devices.CurrentRow?.Tag is not HomeEntity e) { detail.Text = entities.Count == 0 ? "尚无设备。连接后读取真实设备，不会自动发送控制命令。" : "没有符合筛选条件的设备。"; return; }
        detail.Text = e.Name + " · " + StateText(e.State) + (e.Domain == "climate" ? " · 当前温度 " + (double.IsFinite(e.Number("current_temperature", double.NaN)) ? e.Number("current_temperature").ToString("0.#") : "—") : "");
        actions.Enabled = online && !busy && e.IsAvailable;
        void SendButton(string text, string service, Dictionary<string, object?>? extra = null, bool allowed = true)
        {
            if (!allowed || !Supports(e, service)) return;
            var b = HomeUi.Button(text, () => _ = Run(async () => { if (client == null) return; await client.CallAsync(e.Domain, service, e.EntityId, extra, lifetime.Token); status.Text = "命令已提交，正在读取设备状态…"; await Task.Delay(700, lifetime.Token); await RefreshAsync(); })); b.Width = 120; b.Margin = new(0, 0, 8, 8); actions.Controls.Add(b);
        }
        void Choice(string caption, string attribute, string service, string key)
        {
            var values = e.Strings(attribute); if (values.Length == 0 || !Supports(e, service)) return;
            var row = new FlowLayoutPanel { AutoSize = true, Height = 44, WrapContents = false, Margin = new(0, 0, 12, 8) };
            var select = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 145 }; select.Items.AddRange(values);
            select.SelectedItem = e.String(key, e.State); if (select.SelectedIndex < 0) select.SelectedIndex = 0;
            row.Controls.Add(select); var b = HomeUi.Button(caption, () => _ = Run(async () => { if (client == null || select.SelectedItem is not string value) return; await client.CallAsync(e.Domain, service, e.EntityId, new() { [key] = value }, lifetime.Token); await Task.Delay(700, lifetime.Token); await RefreshAsync(); })); row.Controls.Add(b); actions.Controls.Add(row);
        }
        void Number(string caption, string key, string service, double value, double min, double max, double step)
        {
            if (!Supports(e, service) || !double.IsFinite(min) || !double.IsFinite(max) || min > max || min < -10000 || max > 10000) return;
            var row = new FlowLayoutPanel { AutoSize = true, Height = 44, WrapContents = false, Margin = new(0, 0, 12, 8) };
            var number = new NumericUpDown { Width = 92, DecimalPlaces = step < 1 ? 1 : 0, Minimum = (decimal)min, Maximum = (decimal)max, Increment = (decimal)Math.Clamp(step, 0.1, 100) };
            number.Value = (decimal)Math.Clamp(double.IsFinite(value) ? value : min, min, max); row.Controls.Add(number);
            row.Controls.Add(HomeUi.Button(caption, () => _ = Run(async () => { if (client == null) return; await client.CallAsync(e.Domain, service, e.EntityId, new() { [key] = (double)number.Value }, lifetime.Token); await Task.Delay(700, lifetime.Token); await RefreshAsync(); }))); actions.Controls.Add(row);
        }
        switch (e.Domain)
        {
            case "climate":
                SendButton("开启", "turn_on", allowed: e.HasFeature(256)); SendButton("关闭", "turn_off", allowed: e.HasFeature(128));
                Choice("设置模式", "hvac_modes", "set_hvac_mode", "hvac_mode");
                if (e.HasFeature(1)) Number("设置温度", "temperature", "set_temperature", e.Number("temperature", 24), e.Number("min_temp", 7), e.Number("max_temp", 35), e.Number("target_temp_step", 1));
                if (e.HasFeature(8)) Choice("设置风速", "fan_modes", "set_fan_mode", "fan_mode");
                if (e.HasFeature(16)) Choice("设置预设", "preset_modes", "set_preset_mode", "preset_mode");
                break;
            case "fan":
                SendButton("开启", "turn_on", allowed: e.HasFeature(32)); SendButton("关闭", "turn_off", allowed: e.HasFeature(16));
                if (e.HasFeature(1)) Number("设置风量 %", "percentage", "set_percentage", e.Number("percentage"), 0, 100, e.Number("percentage_step", 1));
                if (e.HasFeature(8)) Choice("设置模式", "preset_modes", "set_preset_mode", "preset_mode");
                break;
            case "media_player":
                SendButton("开机", "turn_on", allowed: e.HasFeature(128)); SendButton("关机", "turn_off", allowed: e.HasFeature(256));
                SendButton("播放", "media_play", allowed: e.HasFeature(16384)); SendButton("暂停", "media_pause", allowed: e.HasFeature(1));
                SendButton("音量 −", "volume_down", allowed: e.HasFeature(1024)); SendButton("音量 ＋", "volume_up", allowed: e.HasFeature(1024));
                SendButton(e.Bool("is_volume_muted") ? "取消静音" : "静音", "volume_mute", new() { ["is_volume_muted"] = !e.Bool("is_volume_muted") }, e.HasFeature(8));
                if (e.HasFeature(4)) Number("设置音量", "volume_level", "volume_set", e.Number("volume_level"), 0, 1, 0.1);
                if (e.HasFeature(2048)) Choice("切换输入源", "source_list", "select_source", "source");
                break;
            case "switch": case "light": SendButton("开启", "turn_on"); SendButton("关闭", "turn_off"); break;
        }
        if (actions.Controls.Count == 0) { var text = Ui.Label("此实体没有向工具箱提供可用操作。可在 HA 中检查设备能力。", 10, Ui.Muted); text.Size = new(670, 48); actions.Controls.Add(text); }
        if (!e.IsAvailable) detail.Text += " · 设备离线，控制已停用";
        StyleInputs(actions);
    }
    void BuildPc(TabPage tab)
    {
        var list = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoScroll = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new(18) };
        void Text(string value, int height, Color? color = null) { var l = Ui.Label(value, 10, color ?? Ui.Text); l.Size = new(860, height); list.Controls.Add(l); }
        Text("让 Home Assistant 调用这台电脑", 40, Ui.Cyan);
        Text("可唤起工具箱、锁屏、调节音量、切换静音及播放 / 暂停。手机入口是 HA App 或网页；这不会在米家 App 中添加电脑。", 66);
        Text("选择家庭 Wi-Fi 的 IPv4 地址。服务只绑定此地址；关闭控制桥或退出工具箱后停止。重开工具箱后需手动启用。", 66, Ui.Muted);
        foreach (var adapter in NetworkInterface.GetAllNetworkInterfaces().Where(a => a.OperationalStatus == OperationalStatus.Up && a.NetworkInterfaceType != NetworkInterfaceType.Loopback).OrderByDescending(a => a.NetworkInterfaceType == NetworkInterfaceType.Wireless80211))
            foreach (var ip in adapter.GetIPProperties().UnicastAddresses.Where(a => a.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork && !IPAddress.IsLoopback(a.Address))) interfaces.Items.Add(new InterfaceChoice(adapter.Name, ip.Address));
        interfaces.Items.Add(new InterfaceChoice("仅本机测试", IPAddress.Loopback)); interfaces.SelectedIndex = 0;
        var endpoint = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new(0, 6, 0, 14) };
        endpoint.Controls.Add(interfaces); var portLabel = Ui.Label("端口", 9); portLabel.Size = new(50, 30); endpoint.Controls.Add(portLabel); endpoint.Controls.Add(port); list.Controls.Add(endpoint);
        var row = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new(0, 0, 0, 14) }; row.Controls.AddRange([bridgeToggle, export]); list.Controls.Add(row);
        bridgeStatus.Size = new(860, 74); list.Controls.Add(bridgeStatus);
        Text("控制密钥（仅在启用后显示为掩码；加密保存在当前 Windows 账号下）", 42, Ui.Muted);
        list.Controls.Add(bridgeToken);
        var copy = HomeUi.Button("复制控制密钥", () => { if (bridge?.IsRunning == true) { Clipboard.SetText(bridge.Token); bridgeStatus.Text = "已复制控制密钥。请只交给你自己的 HA；剪贴板中含有效凭据。"; } }); copy.Width = 165; copy.Margin = new(0, 10, 0, 14); list.Controls.Add(copy);
        Text("导出后按说明把按钮与 REST 命令加入 HA。配置包含独立的明文 secrets 片段，请妥善保存。Windows 如阻止连接，需为程序允许“专用网络”；工具箱不会自动更改防火墙。", 92, Ui.Muted);
        Text("本接口使用局域网 HTTP，请只在可信家庭网络使用，不要将端口映射到公网。电脑睡眠或关机时桥不可用。", 66, Ui.Muted);
        tab.Controls.Add(list);
        list.SizeChanged += (_, _) => { int w = Math.Max(300, list.ClientSize.Width - 54); foreach (Control c in list.Controls) if (c is Label) c.Width = w; bridgeToken.Width = Math.Min(620, w); interfaces.Width = Math.Min(360, Math.Max(180, w - 170)); };
    }
    void ToggleBridge()
    {
        try
        {
            if (bridge?.IsRunning == true) { bridge.Dispose(); bridge = null; bridgeToken.Clear(); bridgeStatus.Text = "电脑控制桥已关闭，导出的按钮暂不可用。"; }
            else
            {
                if (interfaces.SelectedItem is not InterfaceChoice selected) return;
                var secret = new PcBridgeTokenStore(Path.Combine(folder, "home")).LoadOrCreate();
                PcControlBridge? created = null;
                created = new PcControlBridge(selected.Address, (int)port.Value, action =>
                {
                    if (!IsDisposed && IsHandleCreated) BeginInvoke(() => { try { if (ReferenceEquals(bridge, created) && created?.IsRunning == true) PcActions.Execute(action, showToolbox); } catch { bridgeStatus.Text = "电脑指令执行失败，请检查当前 Windows 会话状态。"; } });
                }, secret);
                bridge = created; bridge.Start(); bridgeToken.Text = secret;
                bridgeStatus.Text = $"电脑控制桥运行中 · http://{bridge.Address}:{bridge.Port} · 需要 Bearer 密钥。该地址尚未通过手机或 HA 连接验证。";
            }
        }
        catch (Exception) { bridge?.Dispose(); bridge = null; bridgeToken.Clear(); bridgeStatus.Text = "电脑控制桥启动失败，请检查地址是否有效、端口是否被占用，以及本机文件权限。"; }
        bool running = bridge?.IsRunning == true; bridgeToggle.Text = running ? "关闭电脑控制桥" : "启用电脑控制桥"; export.Enabled = running; interfaces.Enabled = port.Enabled = !running;
    }
    void ExportBridge()
    {
        if (bridge?.IsRunning != true) return;
        using var dialog = new FolderBrowserDialog { Description = "选择空目录保存 HA 配置（含独立的明文控制密钥）", UseDescriptionForTitle = true };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        try { var files = bridge.ExportHa(dialog.SelectedPath); bridgeStatus.Text = $"已导出 {files.Count} 个文件到所选目录。按导出说明配置 HA；尚未建立米家设备绑定。"; }
        catch { bridgeStatus.Text = "导出失败。请选择没有同名配置文件的目录，并确认有写入权限。"; }
    }
    void BuildMijia(TabPage tab)
    {
        var flow = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoScroll = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new(20) };
        foreach (var text in new[] { "手机接入研究 · 暂存", "当前阶段优先完成电脑端的家电控制台。手机米家设备注册与蓝牙接入实验保留在此，待以后继续。", "普通 Windows 程序要成为米家设备，仍需完成对应的设备身份与绑定流程；实验广播不代表手机已发现、添加或绑定成功。", "电脑控制桥是供 Home Assistant 调用电脑的可选功能。只有手动启用才监听局域网；日常控制净化器和电视无需启用它。" })
        { var l = Ui.Label(text, 11, flow.Controls.Count == 0 ? Ui.Amber : Ui.Text, flow.Controls.Count == 0); l.Size = new(860, flow.Controls.Count == 0 ? 52 : 94); flow.Controls.Add(l); }
        var links = new FlowLayoutPanel { AutoSize = true };
        links.Controls.Add(HomeUi.Button("小米官方接入说明", () => OpenUrl("https://iot.mi.com/new/doc/accesses/direct-access/productcenter/create-product")));
        links.Controls.Add(HomeUi.Button("小米官方 HA 集成", () => OpenUrl("https://github.com/XiaoMi/ha_xiaomi_home")));
        var bluetooth = HomeUi.Button("蓝牙接入实验", OpenBleLab); bluetooth.Width = 145; bluetooth.Enabled = File.Exists(Path.Combine(AppContext.BaseDirectory, "tools", "ble-lab", "OrbitBleLab.exe")); links.Controls.Add(bluetooth); flow.Controls.Add(links); tab.Controls.Add(flow);
        flow.SizeChanged += (_, _) => { foreach (Control c in flow.Controls) if (c is Label) c.Width = Math.Max(300, flow.ClientSize.Width - 54); };
    }
    void OpenHelp() => MessageBox.Show(this, "1. 运行 Home Assistant，安装小米官方 Xiaomi Home 集成。\n2. 在 HA 中自行登录小米账号，选择同一家庭与地区，确认空调、净化器、电视已导入。\n3. 在 HA 用户个人资料的安全页创建长期访问令牌，填入本页。不要填写小米密码。\n4. 填写 HA 地址并连接；列表只显示 HA 真实返回的实体，控制项取决于型号。\n\n完整步骤见发布目录中的 HomeSetup.md。", "连接家庭设备", MessageBoxButtons.OK, MessageBoxIcon.Information);
    void OpenBleLab()
    {
        string file = Path.Combine(AppContext.BaseDirectory, "tools", "ble-lab", "OrbitBleLab.exe");
        try { Process.Start(new ProcessStartInfo(file) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(file)! }); }
        catch { MessageBox.Show(this, "蓝牙实验程序无法启动，请检查发布目录是否完整。", "蓝牙接入实验"); }
    }
    static void StyleInputs(Control root)
    {
        foreach (Control control in root.Controls)
        {
            if (control is TextBox or ComboBox or NumericUpDown) { control.BackColor = Ui.Card; control.ForeColor = Ui.Text; }
            if (control is ComboBox combo && combo.DrawMode != DrawMode.OwnerDrawFixed)
            {
                combo.DrawMode = DrawMode.OwnerDrawFixed;
                combo.DrawItem += (_, e) =>
                {
                    using var background = new SolidBrush(Ui.Card); e.Graphics.FillRectangle(background, e.Bounds);
                    string text = e.Index >= 0 && e.Index < combo.Items.Count ? combo.Items[e.Index]?.ToString() ?? "" : combo.Text;
                    TextRenderer.DrawText(e.Graphics, text, combo.Font, e.Bounds, combo.Enabled ? Ui.Text : Ui.Muted, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping | TextFormatFlags.PreserveGraphicsTranslateTransform);
                    e.DrawFocusRectangle();
                };
            }
            if (control.HasChildren) StyleInputs(control);
        }
    }
    static void OpenUrl(string url) { try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); } catch { } }
    internal void AddAirConditionerPage(Control page)
    {
        var tab = mainTabs.TabPages.Cast<TabPage>().FirstOrDefault(t => t.Text == "空调");
        if (tab == null) { tab = new TabPage("空调") { BackColor = Ui.Bg }; mainTabs.TabPages.Insert(1, tab); }
        foreach (Control previous in tab.Controls.Cast<Control>().ToArray()) previous.Dispose();
        tab.Controls.Clear(); page.Dock = DockStyle.Fill; tab.Controls.Add(page); StyleInputs(page);
    }
    internal void LoadPreview(List<HomeEntity> preview, HashSet<string> previewServices)
    { entities = preview; services = previewServices; online = false; status.Text = "界面检查用合成数据 · 未连接家电 · 控制不可用"; Populate(); }
    internal void SelectPreviewTab(string title)
    {
        title = title switch { "HA 家电控制" => "HA 辅助控制", "米家接入条件" => "手机接入研究", "净化器直连" => "净化器", "小米电视直连" => "客厅电视", _ => title };
        TabPage? Find(Control root) { foreach (Control c in root.Controls) { if (c is TabPage tab && tab.Text == title) return tab; var nested = Find(c); if (nested != null) return nested; } return null; }
        var target = Find(this) ?? throw new ArgumentException("找不到控制台页面。", nameof(title));
        for (Control? current = target; current != null; current = current.Parent) if (current is TabPage tab && tab.Parent is TabControl tabs) tabs.SelectedTab = tab;
    }
    protected override void Dispose(bool disposing)
    {
        if (disposing && !released) { released = true; refresh.Stop(); refresh.Dispose(); lifetime.Cancel(); bridge?.Dispose(); client?.Dispose(); lifetime.Dispose(); }
        base.Dispose(disposing);
    }
    sealed record InterfaceChoice(string Name, IPAddress Address) { public override string ToString() => Name + " · " + Address; }
}
