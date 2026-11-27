using System.Net;
using System.Net.Sockets;

namespace OrbitToolbox;

// The local miIO path controls saved, owned devices directly; it does not enroll this PC in Mijia.
internal sealed class MiioLanPage : UserControl
{
    const string SupportedModel = "zhimi.airpurifier.m2";
    readonly MiioLanStore store;
    readonly CancellationTokenSource lifetime = new();
    readonly System.Windows.Forms.Timer poll = new() { Interval = 8000 };
    readonly DataGridView devices = new()
    {
        Dock = DockStyle.Fill, ReadOnly = true, AllowUserToAddRows = false, AllowUserToDeleteRows = false,
        AllowUserToResizeRows = false, MultiSelect = false, SelectionMode = DataGridViewSelectionMode.FullRowSelect,
        AutoGenerateColumns = false, RowHeadersVisible = false, BackgroundColor = Ui.Bg, BorderStyle = BorderStyle.None,
        EnableHeadersVisualStyles = false, AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill
    };
    readonly Label status = Ui.Label("选择已保存设备后，可读取状态。所有控制均需点击按钮。", 9, Ui.Muted);
    readonly Label connection = Ui.Label("尚未选择设备。", 10, Ui.Text);
    readonly TextBox ip = new() { PlaceholderText = "例如 192.168.1.28", Dock = DockStyle.Fill };
    readonly TextBox model = new() { Text = SupportedModel, Dock = DockStyle.Fill };
    readonly TextBox token = new() { UseSystemPasswordChar = true, Dock = DockStyle.Fill, MaxLength = 32 };
    readonly ComboBox mode = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 155 };
    readonly NumericUpDown favorite = new() { Minimum = 0, Maximum = 16, Width = 75 };
    readonly FlowLayoutPanel controls = new() { Dock = DockStyle.Fill, WrapContents = true };
    readonly Dictionary<string, Label> metrics = new(StringComparer.Ordinal);
    readonly List<Control> editorControls = [];
    readonly Button read;
    readonly Button remove;
    readonly Button editorToggle;
    Button? updateAddress;
    Control? deviceEditor;
    TableLayoutPanel? pageLayout;
    bool editorExpanded = true;
    DateTime? lastSuccessfulRead;
    List<MiioLanDevice> saved = [];
    MiioLanDevice? selected;
    MiioLanClient? client;
    PurifierStatus? latest;
    bool busy, released, confirmed, binding, modeDirty, levelDirty;
    int selectionVersion;
    internal int SavedDeviceCount => saved.Count;
    internal bool EditorExpanded => editorExpanded;
    internal string ConnectionText => connection.Text;

    public MiioLanPage(string folder)
    {
        store = new MiioLanStore(Path.Combine(folder, "home", "miio"));
        BackColor = Ui.Bg; ForeColor = Ui.Text; Font = Ui.Font(); AutoScroll = true; Padding = new(14);
        var layout = new TableLayoutPanel { Dock = DockStyle.Top, Height = 778, MinimumSize = new(610, 778), ColumnCount = 1, RowCount = 7 };
        foreach (int height in new[] { 66, 150, 48, 132, 110, 224, 48 }) layout.RowStyles.Add(new(SizeType.Absolute, height));
        pageLayout = layout; layout.ColumnStyles.Add(new(SizeType.Percent, 100)); Controls.Add(layout);
        var intro = Ui.Label("空气净化器 · 局域网直连\n查看空气质量、温湿度、滤芯与运行状态。", 11, Ui.Text, true);
        intro.Dock = DockStyle.Fill; layout.Controls.Add(intro, 0, 0);
        ConfigureGrid(); layout.Controls.Add(devices, 0, 1);
        var toolbar = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, Padding = new(0, 7, 0, 0) };
        toolbar.ColumnStyles.Add(new(SizeType.Absolute, 130)); toolbar.ColumnStyles.Add(new(SizeType.Absolute, 145)); toolbar.ColumnStyles.Add(new(SizeType.Percent, 100));
        read = HomeUi.Button("刷新状态", () => _ = Run(ReadAsync)); read.Width = 120;
        remove = HomeUi.Button("移除本机配置", RemoveSelected); remove.Width = 150;
        editorToggle = HomeUi.Button("设备设置", () => SetEditorExpanded(!editorExpanded)); editorToggle.Width = 135;
        toolbar.Controls.Add(read, 0, 0); toolbar.Controls.Add(editorToggle, 1, 0); connection.Dock = DockStyle.Fill; toolbar.Controls.Add(connection, 2, 0); layout.Controls.Add(toolbar, 0, 2);
        BuildMetrics(layout); BuildControls(); layout.Controls.Add(controls, 0, 4);
        deviceEditor = BuildEditor(); layout.Controls.Add(deviceEditor, 0, 5); status.Dock = DockStyle.Fill; layout.Controls.Add(status, 0, 6);
        StyleInputs(this);
        try { saved = store.Load(); Populate(); SetEditorExpanded(saved.Count == 0); }
        catch { status.Text = "本机设备配置读取失败。原配置未覆盖，请检查加密文件或当前 Windows 账号。"; SetEnabledState(); }
        poll.Tick += async (_, _) =>
        {
            if (!busy && !released && Visible && IsHandleCreated && FindForm()?.Visible == true && client != null)
                await Run(ReadAsync);
        };
        // Construction only reads local encrypted configuration; polling is read-only and requires a visible page.
        poll.Start();
        SizeChanged += (_, _) => SetEditorExpanded(editorExpanded);
    }
    void ConfigureGrid()
    {
        devices.ColumnHeadersDefaultCellStyle = new() { BackColor = Ui.Side, ForeColor = Ui.Text, Font = Ui.Font(9, FontStyle.Bold) };
        devices.DefaultCellStyle = new() { BackColor = Ui.Card, ForeColor = Ui.Text, SelectionBackColor = Color.FromArgb(35, 72, 89), SelectionForeColor = Ui.Text, Font = Ui.Font(9) };
        devices.GridColor = Ui.Border; devices.RowTemplate.Height = 32;
        devices.Columns.Add(new DataGridViewTextBoxColumn { Name = "ip", HeaderText = "设备 IP", FillWeight = 95 });
        devices.Columns.Add(new DataGridViewTextBoxColumn { Name = "model", HeaderText = "设备型号", FillWeight = 140 });
        devices.Columns.Add(new DataGridViewTextBoxColumn { Name = "support", HeaderText = "直连支持", FillWeight = 100 });
        devices.SelectionChanged += (_, _) => SelectDevice();
    }
    void BuildMetrics(TableLayoutPanel parent)
    {
        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 4, RowCount = 2, Padding = new(0, 5, 0, 6) };
        for (int i = 0; i < 4; i++) grid.ColumnStyles.Add(new(SizeType.Percent, 25));
        grid.RowStyles.Add(new(SizeType.Percent, 50)); grid.RowStyles.Add(new(SizeType.Percent, 50));
        string[] names = ["电源", "模式", "空气质量（AQI）", "喜爱风量", "湿度", "温度", "滤芯剩余", "最近成功读取"];
        for (int i = 0; i < names.Length; i++)
        {
            var label = Ui.Label(names[i] + "\n—", 10, Ui.Text); label.Dock = DockStyle.Fill; label.BackColor = Ui.Card; label.Padding = new(10, 6, 0, 0); label.Margin = new(0, 0, 7, 7);
            metrics[names[i]] = label; grid.Controls.Add(label, i % 4, i / 4);
        }
        parent.Controls.Add(grid, 0, 3);
    }
    void BuildControls()
    {
        var on = HomeUi.Button("开启净化器", () => _ = SendAsync(c => c.SetPowerAsync(true, lifetime.Token)));
        var off = HomeUi.Button("关闭净化器", () => _ = SendAsync(c => c.SetPowerAsync(false, lifetime.Token)));
        on.Margin = off.Margin = new(0, 0, 8, 8); controls.Controls.AddRange([on, off]);
        mode.Items.AddRange([new ModeChoice("auto", "自动（auto）"), new ModeChoice("silent", "睡眠（silent）"), new ModeChoice("favorite", "喜爱（favorite）")]); mode.SelectedIndex = 0;
        mode.SelectedIndexChanged += (_, _) => { if (!binding) modeDirty = true; };
        favorite.ValueChanged += (_, _) => { if (!binding) levelDirty = true; };
        var modeRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new(0, 0, 12, 8) };
        modeRow.Controls.Add(mode);
        modeRow.Controls.Add(HomeUi.Button("设置模式", () =>
        {
            if (mode.SelectedItem is ModeChoice choice)
                _ = SendAsync(c => c.SetModeAsync(choice.Value, lifetime.Token), () => modeDirty = false);
        })); controls.Controls.Add(modeRow);
        var levelRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new(0, 0, 12, 8) };
        levelRow.Controls.Add(favorite);
        var levelButton = HomeUi.Button("设置喜爱风量", () =>
        {
            int level = (int)favorite.Value;
            _ = SendAsync(c => c.SetFavoriteLevelAsync(level, lifetime.Token), () => levelDirty = false);
        }); levelButton.Width = 145; levelRow.Controls.Add(levelButton); controls.Controls.Add(levelRow);
        var note = Ui.Label("风量范围 0–16；选择“喜爱”模式后使用该风量。", 9, Ui.Muted);
        note.Size = new(740, 36); controls.Controls.Add(note);
        controls.SizeChanged += (_, _) => note.Width = Math.Max(300, controls.ClientSize.Width - 25);
    }
    Control BuildEditor()
    {
        var group = new GroupBox { Text = "手动添加 / 更新本机设备", Dock = DockStyle.Fill, ForeColor = Ui.Text, Font = Ui.Font(9), Padding = new(12, 22, 12, 5) };
        var form = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 5 };
        form.ColumnStyles.Add(new(SizeType.Absolute, 95)); form.ColumnStyles.Add(new(SizeType.Percent, 100));
        foreach (int height in new[] { 31, 31, 31, 41, 28 }) form.RowStyles.Add(new(SizeType.Absolute, height));
        form.Controls.Add(Ui.Label("设备 IPv4", 9), 0, 0); form.Controls.Add(ip, 1, 0);
        form.Controls.Add(Ui.Label("型号", 9), 0, 1); form.Controls.Add(model, 1, 1);
        form.Controls.Add(Ui.Label("Token", 9), 0, 2); form.Controls.Add(token, 1, 2);
        var save = HomeUi.Button("新增 / 更新密钥", SaveDevice, true); save.Width = 145;
        updateAddress = HomeUi.Button("更新所选 IP", UpdateSelectedAddress); updateAddress.Width = 145;
        var editorButtons = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, Padding = new(0, 3, 0, 0) };
        editorButtons.Controls.AddRange([save, updateAddress, remove]); form.Controls.Add(editorButtons, 1, 3);
        var note = Ui.Label("密钥在本机加密保存。更换 IP 可直接更新，无需重新输入密钥；移除只删除本机配置。", 9, Ui.Muted);
        note.Dock = DockStyle.Fill; form.Controls.Add(note, 0, 4); form.SetColumnSpan(note, 2);
        editorControls.AddRange([ip, model, token, save]); group.Controls.Add(form); return group;
    }
    void SetEditorExpanded(bool expanded)
    {
        editorExpanded = expanded;
        if (deviceEditor != null) deviceEditor.Visible = expanded;
        if (pageLayout != null)
        {
            pageLayout.RowStyles[5].Height = expanded ? 224 : 0;
            int listHeight = Math.Clamp(34 + saved.Count * 32, 75, 150); pageLayout.RowStyles[1].Height = listHeight;
            int controlHeight = ClientSize.Width < 900 ? 146 : 110; pageLayout.RowStyles[4].Height = controlHeight;
            int height = 294 + controlHeight + listHeight + (expanded ? 224 : 0); pageLayout.MinimumSize = new(610, height); pageLayout.Height = height;
        }
        editorToggle.Text = expanded ? "收起设备设置" : "设备设置";
    }
    void UpdateSelectedAddress()
    {
        if (busy || selected == null) return;
        try
        {
            var updated = store.UpdateAddress(selected.Ip, ip.Text.Trim());
            saved = store.Load(); Populate(updated.Ip);
            status.Text = "设备 IP 已更新，原密钥已保留。点击刷新读取当前地址的状态。";
        }
        catch (MiioLanException ex) { status.Text = ex.Message; }
        catch { status.Text = "设备 IP 更新失败，请检查地址及本机文件权限。"; }
    }
    void Populate(string? selectedIp = null)
    {
        binding = true;
        try
        {
            devices.Rows.Clear();
            foreach (var entry in saved)
            {
                int index = devices.Rows.Add(entry.Ip, entry.Model, entry.Model == SupportedModel ? "净化器可控制" : "已记录，尚未支持控制");
                devices.Rows[index].Tag = entry;
                if (entry.Ip == selectedIp) devices.CurrentCell = devices.Rows[index].Cells[0];
            }
        }
        finally { binding = false; }
        SelectDevice();
    }
    void SelectDevice()
    {
        if (binding || released) return;
        var next = devices.CurrentRow?.Tag as MiioLanDevice;
        if (next == selected) { SetEnabledState(); return; }
        selectionVersion++;
        client?.Dispose(); client = null; selected = next; latest = null; confirmed = false; modeDirty = levelDirty = false; lastSuccessfulRead = null;
        foreach (var metric in metrics) metric.Value.Text = metric.Key + "\n—";
        ip.Text = next?.Ip ?? ""; model.Text = next?.Model ?? SupportedModel; token.Clear();
        if (next == null) { connection.Text = "尚无已保存设备。"; status.Text = "填写设备 IP、型号和 Token 后，点击保存。"; }
        else if (next.Model != SupportedModel)
        {
            connection.Text = next.Ip + " · 此型号暂不支持";
            status.Text = "设备信息已保存。此型号暂未适配直连控制。";
        }
        else
        {
            try { client = new MiioLanClient(next); connection.Text = next.Ip + " · 等待读取"; status.Text = "点击刷新状态，或等待页面可见时的 8 秒只读刷新。"; }
            catch { connection.Text = "设备配置无效"; status.Text = "设备配置无效，请重新填写 IP、型号和 Token。"; }
        }
        SetEnabledState();
    }
    void SaveDevice()
    {
        if (busy) return;
        if (!IPAddress.TryParse(ip.Text.Trim(), out var address) || address.AddressFamily != AddressFamily.InterNetwork
            || address.Equals(IPAddress.Any) || address.Equals(IPAddress.Broadcast) || IPAddress.IsLoopback(address))
        { status.Text = "请填写家电的有效 IPv4 地址。"; return; }
        string deviceModel = model.Text.Trim(); string secret = token.Text.Trim();
        if (deviceModel.Length is < 3 or > 100 || deviceModel.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('.' or '_' or '-')))
        { status.Text = "请填写正确的设备型号，例如 zhimi.airpurifier.m2。"; return; }
        if (secret.Length != 32 || !secret.All(char.IsAsciiHexDigit)) { status.Text = "Token 应为 32 位十六进制字符。"; return; }
        try
        {
            var entry = new MiioLanDevice(address.ToString(), deviceModel, secret);
            var next = saved.Where(d => d.Ip != entry.Ip).Append(entry).ToList();
            store.Save(next); saved = next; token.Clear(); Populate(entry.Ip); SetEditorExpanded(false);
            status.Text = "设备信息已保存，点击刷新读取状态。";
        }
        catch { status.Text = "设备配置保存失败。请检查填写内容及本机文件权限。"; }
    }
    void RemoveSelected()
    {
        if (busy || selected == null) return;
        try
        {
            var next = saved.Where(d => d.Ip != selected.Ip).ToList(); store.Save(next); saved = next; Populate();
            if (saved.Count == 0) SetEditorExpanded(true);
            status.Text = "已移除本机设备配置，米家绑定及家电设置未改变。";
        }
        catch { status.Text = "本机配置删除失败，请检查文件权限。"; }
    }
    async Task ReadAsync()
    {
        var current = client; var device = selected; int version = selectionVersion;
        if (released || current == null || device == null) return;
        bool CurrentSelection() => !released && !IsDisposed && version == selectionVersion && ReferenceEquals(current, client);
        if (!confirmed)
        {
            var info = await current.InfoAsync(lifetime.Token);
            if (!CurrentSelection()) return;
            if (info.Model != SupportedModel)
            {
                confirmed = false; latest = null; connection.Text = device.Ip + " · 实际型号不匹配";
                status.Text = "设备返回的型号不是 zhimi.airpurifier.m2，控制已停用。请核对 IP 和保存的设备型号。"; return;
            }
            confirmed = true;
        }
        var snapshot = await current.ReadPurifierAsync(lifetime.Token);
        if (!CurrentSelection()) return;
        ShowSnapshot(snapshot, device.Ip);
    }
    void ShowSnapshot(PurifierStatus snapshot, string address)
    {
        latest = snapshot; lastSuccessfulRead = DateTime.Now; connection.Text = address + " · 已连接";
        void Value(string key, string text) => metrics[key].Text = key + "\n" + text;
        Value("电源", snapshot.Power ? "开启" : "关闭");
        Value("模式", snapshot.Mode switch { "auto" => "自动", "silent" => "睡眠", "favorite" => "喜爱", _ => snapshot.Mode });
        Value("空气质量（AQI）", snapshot.Aqi?.ToString() ?? "—"); Value("喜爱风量", snapshot.FavoriteLevel?.ToString() ?? "—");
        Value("湿度", snapshot.Humidity is int humidity ? humidity + " %" : "—");
        Value("温度", snapshot.Temperature is double temperature ? temperature.ToString("0.#") + " °C" : "—");
        Value("滤芯剩余", snapshot.FilterLife is int life ? life + " %" : "—"); Value("最近成功读取", lastSuccessfulRead.Value.ToString("HH:mm:ss"));
        binding = true;
        try
        {
            if (!modeDirty) foreach (ModeChoice choice in mode.Items) if (choice.Value == snapshot.Mode) { mode.SelectedItem = choice; break; }
            if (!levelDirty && snapshot.FavoriteLevel is int level) favorite.Value = Math.Clamp(level, 0, 16);
        }
        finally { binding = false; }
        status.Text = "状态读取于 " + DateTime.Now.ToString("HH:mm:ss") + " · 页面可见时每 8 秒只读刷新。";
    }
    Task SendAsync(Func<MiioLanClient, Task> action, Action? accepted = null)
    {
        // This method is only called from explicit button handlers, never selection, binding, or polling.
        if (busy || released || IsDisposed || client == null || latest == null || !confirmed || selected?.Model != SupportedModel) return Task.CompletedTask;
        var current = client; int version = selectionVersion;
        return Run(async () =>
        {
            await action(current);
            if (released || IsDisposed || version != selectionVersion || !ReferenceEquals(current, client)) return;
            accepted?.Invoke();
            status.Text = "命令已被设备接受，正在读取当前状态…";
            await Task.Delay(350, lifetime.Token);
            if (released || IsDisposed || version != selectionVersion || !ReferenceEquals(current, client)) return;
            await ReadAsync();
        });
    }
    async Task Run(Func<Task> work)
    {
        if (busy || released || IsDisposed) return;
        int version = selectionVersion;
        busy = true; SetEnabledState();
        try { await work(); }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (!released && !IsDisposed && version == selectionVersion)
            {
                latest = null; confirmed = false;
                foreach (var metric in metrics) metric.Value.Text = metric.Key + "\n—";
                metrics["最近成功读取"].Text = "最近成功读取\n" + (lastSuccessfulRead?.ToString("HH:mm:ss") ?? "—");
                connection.Text = selected == null ? "尚未选择设备。" : selected.Ip + " · 当前读取失败";
                status.Text = ex is MiioLanException ? ex.Message : "局域网操作失败，请检查设备在线状态、IP 和 Token。";
            }
        }
        finally { busy = false; if (!released && !IsDisposed) SetEnabledState(); }
    }
    void SetEnabledState()
    {
        devices.Enabled = !busy; read.Enabled = !busy && client != null; remove.Enabled = !busy && selected != null;
        editorToggle.Enabled = !busy;
        foreach (var control in editorControls) control.Enabled = !busy;
        if (updateAddress != null) updateAddress.Enabled = !busy && selected != null;
        bool ready = !busy && confirmed && latest != null && selected?.Model == SupportedModel;
        // Keep containers and explanatory text enabled so dark-theme labels stay readable.
        // Only the actual action inputs are disabled while busy or before authentication.
        controls.Enabled = true;
        void ToggleActions(Control parent)
        {
            foreach (Control control in parent.Controls)
            {
                if (control is Button or ComboBox or NumericUpDown) control.Enabled = ready;
                else { control.Enabled = true; if (control.HasChildren) ToggleActions(control); }
            }
        }
        ToggleActions(controls);
    }
    static void StyleInputs(Control parent)
    {
        foreach (Control control in parent.Controls)
        {
            if (control is TextBoxBase or ComboBox or NumericUpDown) { control.BackColor = Ui.Side; control.ForeColor = Ui.Text; control.Font = Ui.Font(9); }
            StyleInputs(control);
        }
    }
    protected override void Dispose(bool disposing)
    {
        if (disposing && !released)
        {
            released = true; poll.Stop(); poll.Dispose(); lifetime.Cancel(); client?.Dispose(); lifetime.Dispose();
        }
        base.Dispose(disposing);
    }
    sealed record ModeChoice(string Value, string Label) { public override string ToString() => Label; }
}
