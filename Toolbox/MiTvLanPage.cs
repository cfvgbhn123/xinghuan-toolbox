namespace OrbitToolbox;

internal sealed class MiTvLanPage : UserControl
{
    readonly MiTvLanStore store;
    readonly Func<string, MiTvLanClient> createClient;
    readonly CancellationTokenSource lifetime = new();
    readonly System.Windows.Forms.Timer poll = new() { Interval = 9000 };
    readonly TextBox ip = new() { Dock = DockStyle.Fill, PlaceholderText = "电视的局域网 IPv4，例如 192.168.1.12" };
    readonly Label name = Ui.Label("尚未连接电视。", 11, Ui.Text, true);
    readonly Label information = Ui.Label("点击连接后，读取电视名称和遥控服务信息。", 9, Ui.Muted);
    readonly Label status = Ui.Label("未连接。填写电视地址后点击连接。", 10, Ui.Muted);
    readonly TableLayoutPanel remote = new() { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1 };
    readonly Button connect;
    readonly Button refresh;
    readonly Button clear;
    MiTvLanSettings? saved;
    MiTvLanClient? client;
    bool busy, connected, pollingAuthorized, released, configInvalid;
    int connectionVersion;
    string? activeIp;
    string lastName = "";
    DateTime? lastSuccessfulRead;
    bool bindingAddress;
    internal int SavedDeviceCount => saved == null ? 0 : 1;
    internal bool Connected => connected;
    internal string ActiveIp => activeIp ?? "";
    internal string InformationText => information.Text;

    public MiTvLanPage(string folder) : this(folder, address => new MiTvLanClient(address)) { }
    internal MiTvLanPage(string folder, Func<string, MiTvLanClient> createClient)
    {
        this.createClient = createClient;
        store = new MiTvLanStore(folder);
        BackColor = Ui.Bg; ForeColor = Ui.Text; Font = Ui.Font(); Padding = new(16); AutoScroll = true;
        var layout = new TableLayoutPanel { Dock = DockStyle.Top, Height = 668, MinimumSize = new(600, 668), ColumnCount = 1, RowCount = 6 };
        foreach (int height in new[] { 64, 166, 66, 220, 86, 66 }) layout.RowStyles.Add(new(SizeType.Absolute, height));
        layout.ColumnStyles.Add(new(SizeType.Percent, 100)); Controls.Add(layout);
        var intro = Ui.Label("客厅电视\n连接后使用方向键、音量键及待机键。", 11, Ui.Text, true); intro.Dock = DockStyle.Fill; layout.Controls.Add(intro, 0, 0);
        connect = HomeUi.Button("连接并保存", () => _ = Run(ConnectAsync), true); connect.Width = 145;
        refresh = HomeUi.Button("读取信息", () => _ = Run(ReadAsync));
        clear = HomeUi.Button("清除本机地址", ClearConnection); clear.Width = 145;
        var config = new GroupBox { Text = "电视连接", Dock = DockStyle.Fill, ForeColor = Ui.Text, Font = Ui.Font(9), Padding = new(12, 20, 12, 6) };
        var form = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 3 };
        form.ColumnStyles.Add(new(SizeType.Absolute, 92)); form.ColumnStyles.Add(new(SizeType.Percent, 100));
        form.RowStyles.Add(new(SizeType.Absolute, 32)); form.RowStyles.Add(new(SizeType.Absolute, 45)); form.RowStyles.Add(new(SizeType.Absolute, 31));
        form.Controls.Add(Ui.Label("电视 IPv4", 9), 0, 0); form.Controls.Add(ip, 1, 0);
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, Padding = new(0, 5, 0, 0) }; buttons.Controls.AddRange([connect, refresh, clear]); form.Controls.Add(buttons, 1, 1);
        name.Dock = DockStyle.Fill; name.AutoEllipsis = true; form.Controls.Add(name, 0, 2); form.SetColumnSpan(name, 2); config.Controls.Add(form); layout.Controls.Add(config, 0, 1);
        information.Dock = DockStyle.Fill; layout.Controls.Add(information, 0, 2);
        BuildRemote(); layout.Controls.Add(remote, 0, 3);
        var note = Ui.Label("“在线”仅表示电视遥控服务可达，不能确认屏幕亮灭或电源状态。\n“待机 / 电源键”可能切换待机；不保证关机后能通过网络开机。音量数值尚未取得，仅提供音量按键。", 10, Ui.Amber); note.Dock = DockStyle.Fill; layout.Controls.Add(note, 0, 4);
        status.Dock = DockStyle.Fill; layout.Controls.Add(status, 0, 5);
        ip.BackColor = Ui.Side; ip.ForeColor = Ui.Text; ip.Font = Ui.Font(9);
        try
        {
            saved = store.Load();
            if (saved != null) { ip.Text = saved.Ip; name.Text = (saved.Name.Length == 0 ? saved.Ip : saved.Name) + "（已保存）"; status.Text = "已保存电视地址，点击“重新连接”即可继续使用。"; }
        }
        catch (MiTvLanException ex) { configInvalid = true; status.Text = ex.Message; }
        catch { configInvalid = true; status.Text = "电视本机配置读取失败，原文件不会被覆盖。"; }
        ip.TextChanged += (_, _) => AddressEdited();
        SetEnabledState();
        poll.Tick += async (_, _) =>
        {
            if (!released && !busy && pollingAuthorized && client != null && Visible && IsHandleCreated && FindForm()?.Visible == true) await Run(ReadAsync);
        };
        poll.Start();
    }
    void BuildRemote()
    {
        remote.ColumnStyles.Add(new(SizeType.Percent, 52)); remote.ColumnStyles.Add(new(SizeType.Percent, 48)); remote.RowStyles.Add(new(SizeType.Percent, 100));
        var arrows = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 3, Padding = new(0, 5, 12, 12) };
        for (int i = 0; i < 3; i++) { arrows.ColumnStyles.Add(new(SizeType.Percent, 33.333f)); arrows.RowStyles.Add(new(SizeType.Percent, 33.333f)); }
        Button Key(string text, string value)
        {
            var button = HomeUi.Button(text, () => _ = SendKeyAsync(value)); button.Dock = DockStyle.Fill; button.Margin = new(4); return button;
        }
        arrows.Controls.Add(Key("上", "up"), 1, 0); arrows.Controls.Add(Key("左", "left"), 0, 1); arrows.Controls.Add(Key("确定", "enter"), 1, 1);
        arrows.Controls.Add(Key("右", "right"), 2, 1); arrows.Controls.Add(Key("下", "down"), 1, 2); remote.Controls.Add(arrows, 0, 0);
        var extras = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = true, Padding = new(8, 5, 0, 0) };
        foreach (var item in new (string Caption, string Key)[] { ("首页", "home"), ("返回", "back"), ("菜单", "menu"), ("音量 ＋", "volumeup"), ("音量 −", "volumedown"), ("待机 / 电源键", "power") })
        {
            var button = Key(item.Caption, item.Key); button.Dock = DockStyle.None; button.Size = new(126, 42); button.Margin = new(0, 0, 9, 10); extras.Controls.Add(button);
        }
        remote.Controls.Add(extras, 1, 0);
    }
    void StopCurrentConnection()
    {
        connectionVersion++; client?.Dispose(); client = null;
        connected = pollingAuthorized = false; activeIp = null;
    }
    void AddressEdited()
    {
        if (bindingAddress || released) return;
        StopCurrentConnection(); name.Text = "待连接 · " + ip.Text.Trim();
        information.Text = lastSuccessfulRead is DateTime last
            ? "上次设备信息：" + lastName + " · 最近成功读取 " + last.ToString("HH:mm:ss") + "。\n当前地址已修改，请重新连接。"
            : "地址已修改，连接后读取电视名称和服务信息。";
        status.Text = "当前未连接。请连接所填写的电视地址。"; SetEnabledState();
    }
    async Task ConnectAsync()
    {
        if (configInvalid) return;
        string address = ip.Text.Trim();
        // End the previous session before trying a new target, including failed reconnects.
        StopCurrentConnection(); int version = connectionVersion;
        name.Text = "正在连接 · " + address; information.Text = "正在读取当前地址的电视信息…";
        var pending = createClient(address);
        try
        {
            var info = await pending.GetInfoAsync(lifetime.Token);
            if (released || IsDisposed || version != connectionVersion || ip.Text.Trim() != address) return;
            var settings = new MiTvLanSettings(address, info.Name); store.Save(settings);
            client = pending; saved = settings; activeIp = address; connected = pollingAuthorized = true;
            ShowInfo(info); status.Text = "已连接并保存 · " + address + " · 选择遥控按键即可操作。";
        }
        finally { if (!ReferenceEquals(client, pending)) pending.Dispose(); }
    }
    async Task ReadAsync()
    {
        var current = client; int version = connectionVersion;
        if (current == null || !pollingAuthorized || activeIp != ip.Text.Trim()) return;
        var info = await current.GetInfoAsync(lifetime.Token);
        if (released || IsDisposed || version != connectionVersion || !ReferenceEquals(client, current)) return;
        connected = true; ShowInfo(info); status.Text = "电视服务在线 · " + activeIp + " · " + DateTime.Now.ToString("HH:mm:ss") + " 读取。";
    }
    void ShowInfo(MiTvLanInfo info)
    {
        lastName = info.Name.Length > 0 ? info.Name : activeIp ?? "电视"; lastSuccessfulRead = DateTime.Now;
        name.Text = lastName;
        information.Text = "当前连接：" + activeIp + " · 最近成功读取 " + lastSuccessfulRead.Value.ToString("HH:mm:ss")
            + "\n设备声明功能：" + (info.Feature.Length == 0 ? "未提供" : string.Join("、", info.Feature)) + "。此页可见时每 9 秒读取连接状态。";
    }
    Task SendKeyAsync(string key)
    {
        if (busy || released || !connected || client == null || activeIp != ip.Text.Trim()) return Task.CompletedTask;
        var current = client; int version = connectionVersion;
        return Run(async () =>
        {
            await current.PressKeyAsync(key, lifetime.Token);
            if (released || IsDisposed || version != connectionVersion || !ReferenceEquals(client, current)) return;
            status.Text = "电视接口已接受按键（" + KeyName(key) + "）；未据此确认电源、音量或播放状态。";
        });
    }
    static string KeyName(string key) => key switch { "up" => "上", "down" => "下", "left" => "左", "right" => "右", "enter" => "确定", "home" => "首页", "back" => "返回", "menu" => "菜单", "volumeup" => "音量增加", "volumedown" => "音量降低", "power" => "待机 / 电源键", _ => "未知" };
    void ClearConnection()
    {
        if (busy || configInvalid) return;
        try
        {
            store.Clear(); StopCurrentConnection(); saved = null; lastName = ""; lastSuccessfulRead = null;
            bindingAddress = true; try { ip.Clear(); } finally { bindingAddress = false; } name.Text = "尚未连接电视。"; information.Text = "本机地址已清除，电视和米家设置没有改变。"; status.Text = "未连接。"; SetEnabledState();
        }
        catch (MiTvLanException ex) { status.Text = ex.Message; }
        catch { status.Text = "本机地址清除失败，请检查文件权限。"; }
    }
    async Task Run(Func<Task> work)
    {
        if (busy || released || IsDisposed) return;
        int version = connectionVersion; busy = true; SetEnabledState();
        try { var operation = work(); version = connectionVersion; await operation; }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (!released && !IsDisposed && version == connectionVersion)
            {
                connected = false;
                name.Text = "当前连接失败 · " + ip.Text.Trim();
                information.Text = lastSuccessfulRead is DateTime last
                    ? "上次设备信息：" + lastName + " · 最近成功读取 " + last.ToString("HH:mm:ss") + "。\n当前连接失败，遥控已停用。"
                    : "当前连接失败，尚未取得有效电视信息。";
                status.Text = ex is MiTvLanException ? ex.Message : "电视连接或操作失败，请检查地址与本机配置。";
            }
        }
        finally { busy = false; if (!released && !IsDisposed) SetEnabledState(); }
    }
    void SetEnabledState()
    {
        ip.Enabled = !busy && !configInvalid; connect.Enabled = !busy && !configInvalid;
        connect.Text = saved != null && saved.Ip == ip.Text.Trim() ? "重新连接" : "连接并保存";
        refresh.Enabled = !busy && client != null && pollingAuthorized; clear.Enabled = !busy && !configInvalid && saved != null;
        void Toggle(Control parent)
        {
            foreach (Control item in parent.Controls)
            {
                if (item is Button) item.Enabled = !busy && connected;
                else if (item.HasChildren) Toggle(item);
            }
        }
        Toggle(remote);
    }
    protected override void Dispose(bool disposing)
    {
        if (disposing && !released) { released = true; connectionVersion++; poll.Stop(); poll.Dispose(); lifetime.Cancel(); client?.Dispose(); lifetime.Dispose(); }
        base.Dispose(disposing);
    }
}
