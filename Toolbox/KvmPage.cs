namespace OrbitToolbox;

internal sealed class KvmPage : Panel
{
    readonly KvmService service;
    readonly List<KvmTarget> devices;
    readonly ComboBox role = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 260, AccessibleName = "KVM角色" };
    readonly CheckBox enabled = new() { Text = "启用 KVM 群控", AutoSize = true, AccessibleName = "KVM开关" };
    readonly ComboBox deviceChoice = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 345, AccessibleName = "子端设备顺序" };
    readonly TextBox host = new() { Width = 450, PlaceholderText = "子端 IPv4，例如 192.168.1.20", AccessibleName = "子端地址" };
    readonly ComboBox address = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 450, AccessibleName = "子端监听地址" };
    readonly NumericUpDown port = new() { Minimum = 1, Maximum = 65535, Width = 160, AccessibleName = "KVM端口" };
    readonly TextBox code = new() { Width = 790, Multiline = true, Height = 64, AccessibleName = "KVM配对码" };
    readonly ComboBox shortcutMode = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 220, AccessibleName = "主端快捷键类型" };
    readonly TextBox shortcutValue = new() { Width = 340, AccessibleName = "主端快捷键内容" };
    readonly FlowLayoutPanel masterPanel = new() { Width = 800, AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false };
    readonly Label status = Ui.Label("", 12, Ui.Cyan, true), addressLabel = Ui.Label("", 11), codeLabel = Ui.Label("", 11);
    readonly Button regenerate, switchButton, cycleButton;
    readonly Label networkPriority = Ui.Label("", 10, Ui.Muted);
    readonly FlowLayoutPanel securePanel = new() { Width = 800, AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false };
    readonly Label secureStatus = Ui.Label("", 10, Ui.Muted);
    Button installSecure = null!, removeSecure = null!;
    readonly System.Windows.Forms.Timer refresh = new() { Interval = 500 };
    int editingIndex, slavePort;
    bool showingSlave, changingDevices;
    Keys chord;
    string sequenceDigits;
    public KvmPage(KvmService service)
    {
        this.service = service; var settings = service.Settings; devices = settings.Targets();
        slavePort = settings.Port; chord = settings.Shortcut.Chord; sequenceDigits = settings.Shortcut.Digits;
        BackColor = Ui.Bg; ForeColor = Ui.Text; Font = Ui.Font(); AutoScroll = true; Padding = new(26, 20, 26, 20);
        var content = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false };
        void Add(Control c, int height = 0) { if (height > 0) c.Size = new(800, height); c.Margin = new(0, 0, 0, 10); content.Controls.Add(c); }
        Add(Ui.Label("KVM 群控设置", 22, Ui.Text, true), 58);
        Add(Ui.Label("固定 Ctrl+Tab：主端 → 子端 1 → 子端 2 → … → 主端，按列表顺序切换在线设备。", 12, Ui.Cyan, true), 44);
        Add(Ui.Label("默认小键盘 753：切到子端 1，再按回主端。切换成功双端显示大号提示。", 11, Ui.Muted), 42);
        role.Items.AddRange(["主端 · 发出键鼠操作", "子端 · 等待主端控制"]); role.SelectedIndex = settings.Role == KvmRole.Slave ? 1 : 0;
        var roleRow = new FlowLayoutPanel { Width = 800, Height = 42 }; roleRow.Controls.Add(role); enabled.Checked = settings.Enabled; enabled.Margin = new(24, 7, 0, 0); roleRow.Controls.Add(enabled); Add(roleRow);
        var targetTitle = Ui.Label("子端设备顺序（Ctrl+Tab 自动跳过离线设备，主端始终在轮换中）", 11, Ui.Text, true); targetTitle.Size = new(800, 34); masterPanel.Controls.Add(targetTitle);
        var deviceRow = new FlowLayoutPanel { Width = 800, Height = 44 }; deviceRow.Controls.Add(deviceChoice);
        Button DeviceAction(string text, Action action) { var b = Ui.Button(text, () => Guard(action)); b.Width = 94; return b; }
        deviceRow.Controls.Add(DeviceAction("添加子端", () => { SaveDevice(); if (devices.Count >= 16) throw new IOException("最多配置 16 台子端。"); devices.Add(new()); editingIndex = devices.Count - 1; RefreshDevices(); LoadDevice(); }));
        deviceRow.Controls.Add(DeviceAction("移除", () => { if (devices.Count == 1) throw new IOException("至少保留一个子端位置。"); devices.RemoveAt(editingIndex); editingIndex = Math.Min(editingIndex, devices.Count - 1); RefreshDevices(); LoadDevice(); }));
        deviceRow.Controls.Add(DeviceAction("上移", () => MoveDevice(-1))); deviceRow.Controls.Add(DeviceAction("下移", () => MoveDevice(1))); masterPanel.Controls.Add(deviceRow);
        var shortcutTitle = Ui.Label("主端独立快捷键：本机 ↔ 子端 1（子端不需要同步此配置）", 11, Ui.Text, true); shortcutTitle.Size = new(800, 34); masterPanel.Controls.Add(shortcutTitle);
        var shortcutRow = new FlowLayoutPanel { Width = 800, Height = 44 }; shortcutMode.Items.AddRange(["小键盘连续数字", "键盘组合键"]);
        shortcutMode.SelectedIndex = (int)settings.Shortcut.Mode; shortcutRow.Controls.Add(shortcutMode); shortcutRow.Controls.Add(shortcutValue); masterPanel.Controls.Add(shortcutRow); Add(masterPanel);
        Add(addressLabel, 28); var endpoint = new Panel { Width = 800, Height = 37 }; endpoint.Controls.Add(host); endpoint.Controls.Add(address); Add(endpoint);
        foreach (var ip in KvmStore.LocalAddresses()) address.Items.Add(ip.ToString()); address.SelectedItem = settings.BindAddress; if (address.SelectedIndex < 0) address.SelectedIndex = 0;
        Add(Ui.Label("连接端口（与当前子端保持一致）", 11), 28); Add(port);
        Add(codeLabel, 28); Add(code);
        var pairing = new FlowLayoutPanel { Width = 800, Height = 42 };
        pairing.Controls.Add(Ui.Button("复制配对码", () => Guard(() => { Clipboard.SetText(code.Text); status.Text = "配对码已复制"; })));
        regenerate = Ui.Button("重新生成配对码", () => Guard(() => code.Text = service.SlaveCode(true))); regenerate.Width = 170; pairing.Controls.Add(regenerate); Add(pairing);
        var actions = new FlowLayoutPanel { Width = 800, Height = 44 };
        var save = Ui.Button("保存并应用", Save, true); save.Width = 150; save.AccessibleName = "保存KVM设置";
        switchButton = Ui.Button("子端 1 / 返回主端", () => service.Toggle()); switchButton.Width = 175;
        cycleButton = Ui.Button("Ctrl+Tab 下一台", () => service.Cycle()); cycleButton.Width = 170;
        var returnLocal = Ui.Button("恢复本机", () => service.ReturnLocal());
        var stop = Ui.Button("停止 KVM", () => Guard(() => { var next = service.Settings.Copy(); next.Enabled = false; service.Apply(next); enabled.Checked = false; }));
        actions.Controls.AddRange([save, switchButton, cycleButton, returnLocal, stop]); Add(actions);
        Add(status, 60); Add(networkPriority, 36);
        var secureTitle = Ui.Label("子端锁屏输入服务", 12, Ui.Text, true); secureTitle.Size = new(800, 32); securePanel.Controls.Add(secureTitle);
        var secureHelp = Ui.Label("在主端输入子端锁屏密码解锁，需要在子端安装一次后台服务，并确认管理员提示。\n密码由你手动输入，程序不保存密码。主端无需安装此服务。", 10, Ui.Muted); secureHelp.Size = new(800, 60); securePanel.Controls.Add(secureHelp);
        var secureActions = new FlowLayoutPanel { Width = 800, Height = 44 };
        installSecure = Ui.Button("安装 / 更新锁屏输入服务", () => ConfigureSecureInput(false)); installSecure.Width = 250;
        removeSecure = Ui.Button("移除锁屏输入服务", () => ConfigureSecureInput(true)); removeSecure.Width = 190;
        secureActions.Controls.AddRange([installSecure, removeSecure]); securePanel.Controls.Add(secureActions);
        secureStatus.Size = new(800, 55); securePanel.Controls.Add(secureStatus); Add(securePanel);
        var preview = Ui.Button("预览大号提示", () => KvmToast.ShowNotice("KVM 切换成功", "正在控制子端 · Ctrl+Tab 下一台 · " + service.Settings.Shortcut.Hint + " 回主端", true)); preview.Width = 170; Add(preview);
        Add(Ui.Label("同一 Wi-Fi 下：先启用子端并保存，再将子端的局域网地址、端口、配对码填入主端。\n子端如出现 Windows 防火墙提示，请允许专用网络通信。隐藏到托盘后继续工作。", 10, Ui.Muted), 70);
        Add(Ui.Label("连续数字间隔最多 1.2 秒，支持 Num Lock 开关。主端 Ctrl+Alt+Pause 紧急断开并恢复本机。\n仅转发键鼠，不传屏幕；控制管理员窗口时请以管理员身份运行子端。子端安装锁屏输入服务后可在锁屏界面手动输入密码解锁。", 10, Ui.Muted), 76);
        foreach (Control field in new Control[] { role, deviceChoice, host, address, port, code, shortcutMode, shortcutValue })
        { field.BackColor = Ui.Card; field.ForeColor = Ui.Text; field.Font = Ui.Font(); }
        foreach (var combo in new[] { role, deviceChoice, address, shortcutMode })
        {
            combo.FlatStyle = FlatStyle.Flat; combo.DrawMode = DrawMode.OwnerDrawFixed; combo.ItemHeight = 25;
            combo.DrawItem += (_, e) =>
            {
                using var background = new SolidBrush((e.State & DrawItemState.Selected) != 0 ? Ui.Border : Ui.Card); e.Graphics.FillRectangle(background, e.Bounds);
                if (e.Index >= 0) TextRenderer.DrawText(e.Graphics, combo.Items[e.Index]?.ToString() ?? "", combo.Font, Rectangle.Inflate(e.Bounds, -4, 0), Ui.Text, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
                e.DrawFocusRectangle();
            };
        }
        shortcutMode.SelectedIndexChanged += (_, _) => RefreshShortcut();
        shortcutValue.TextChanged += (_, _) => { if (shortcutMode.SelectedIndex == 0) sequenceDigits = shortcutValue.Text; };
        shortcutValue.KeyDown += (_, e) =>
        {
            if (shortcutMode.SelectedIndex != 1) return;
            if (e.KeyCode is not (Keys.ControlKey or Keys.Menu or Keys.ShiftKey)) { chord = e.KeyData; RefreshShortcut(); }
            e.SuppressKeyPress = true; e.Handled = true;
        };
        RefreshShortcut(); RefreshDevices(); LoadDevice();
        deviceChoice.SelectedIndexChanged += (_, _) => { if (changingDevices) return; SaveDevice(); editingIndex = Math.Max(0, deviceChoice.SelectedIndex); LoadDevice(); };
        showingSlave = false; SetRole(); role.SelectedIndexChanged += (_, _) => SetRole();
        Controls.Add(content); refresh.Tick += (_, _) => RefreshStatus(); refresh.Start(); RefreshStatus();
    }
    void RefreshShortcut()
    {
        shortcutValue.ReadOnly = shortcutMode.SelectedIndex == 1;
        shortcutValue.Text = shortcutValue.ReadOnly ? new KvmShortcutOptions { Mode = KvmShortcutMode.KeyChord, Chord = chord }.Hint : sequenceDigits;
        shortcutValue.PlaceholderText = shortcutValue.ReadOnly ? "按下组合键，例如 Ctrl+Alt+F12" : "2～8 位数字，默认 753";
    }
    void SaveDevice()
    { if (!showingSlave) { var d = devices[editingIndex]; d.Host = host.Text.Trim(); d.Port = (int)port.Value; d.PairingCode = code.Text.Trim(); } }
    void LoadDevice()
    {
        var d = devices[editingIndex]; host.Text = d.Host; port.Value = Math.Clamp(d.Port, 1, 65535); code.Text = d.PairingCode;
        addressLabel.Text = $"第 {editingIndex + 1} 台子端设备地址"; codeLabel.Text = $"第 {editingIndex + 1} 台子端配对码";
    }
    void RefreshDevices()
    {
        changingDevices = true; deviceChoice.Items.Clear();
        for (int i = 0; i < devices.Count; i++) deviceChoice.Items.Add($"子端 {i + 1} · " + (devices[i].Host.Length > 0 ? devices[i].Host : "待填写地址"));
        deviceChoice.SelectedIndex = editingIndex; changingDevices = false;
    }
    void MoveDevice(int delta)
    {
        int next = editingIndex + delta; if (next < 0 || next >= devices.Count) return; SaveDevice();
        (devices[editingIndex], devices[next]) = (devices[next], devices[editingIndex]); editingIndex = next; RefreshDevices(); LoadDevice();
    }
    void SetRole()
    {
        if (showingSlave) slavePort = (int)port.Value; else SaveDevice();
        showingSlave = role.SelectedIndex == 1; masterPanel.Visible = !showingSlave; host.Visible = !showingSlave; address.Visible = showingSlave;
        code.ReadOnly = showingSlave; regenerate.Visible = showingSlave; securePanel.Visible = showingSlave;
        if (showingSlave)
        { port.Value = Math.Clamp(slavePort, 1, 65535); addressLabel.Text = "子端监听地址（填写到主端设备列表）"; codeLabel.Text = "本机子端配对码（复制到主端）"; Guard(() => code.Text = service.SlaveCode()); }
        else LoadDevice();
    }
    void RefreshStatus()
    {
        networkPriority.Text = "键鼠连接优先级：" + service.NetworkPriorityStatus;
        secureStatus.Text = service.SecureInputStatus;
        status.Text = service.Status; status.ForeColor = service.RemoteActive ? Ui.Green : Ui.Cyan;
        switchButton.Enabled = cycleButton.Enabled = service.Settings.Enabled && service.Settings.Role == KvmRole.Master && service.Connected;
        regenerate.Enabled = !service.Settings.Enabled;
    }
    async void ConfigureSecureInput(bool remove)
    {
        installSecure.Enabled = removeSecure.Enabled = false;
        try
        {
            bool success = remove ? await KvmSecureInstall.RequestRemoveAsync(this) : await KvmSecureInstall.RequestInstallAsync(this);
            if (!success) MessageBox.Show(this, KvmSecureInstall.Status, "KVM 后台服务", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "KVM 后台服务", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
        finally { if (!IsDisposed) { installSecure.Enabled = removeSecure.Enabled = true; RefreshStatus(); } }
    }
    void Save() => Guard(() =>
    {
        SaveDevice(); var next = service.Settings.Copy(); next.Role = showingSlave ? KvmRole.Slave : KvmRole.Master;
        next.Enabled = enabled.Checked; next.BindAddress = address.SelectedItem?.ToString() ?? "";
        next.Devices = devices.Select(d => d.Copy()).ToList(); next.Host = devices[0].Host; next.PairingCode = devices[0].PairingCode;
        next.Port = showingSlave ? (int)port.Value : slavePort;
        next.Shortcut = new() { Mode = (KvmShortcutMode)shortcutMode.SelectedIndex, Digits = sequenceDigits, Chord = chord };
        service.Apply(next); RefreshDevices(); RefreshStatus();
    });
    void Guard(Action action) { try { action(); } catch (Exception ex) { MessageBox.Show(this, ex.Message, "KVM 群控", MessageBoxButtons.OK, MessageBoxIcon.Warning); } }
    protected override void Dispose(bool disposing) { if (disposing) refresh.Dispose(); base.Dispose(disposing); }
}

internal sealed class KvmToast : Form
{
    static readonly List<KvmToast> showing = [];
    readonly System.Windows.Forms.Timer dismiss = new() { Interval = 3500 };
    protected override bool ShowWithoutActivation => true;
    protected override CreateParams CreateParams
    {
        get { var p = base.CreateParams; p.ExStyle |= 0x08000000 | 0x80 | 0x20; return p; } // no activation, tool window, click through
    }
    internal KvmToast(Screen screen, string title, string detail, bool remote)
    {
        AutoScaleMode = AutoScaleMode.Dpi; FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; TopMost = true;
        Opacity = 0.97; BackColor = Ui.Side; ForeColor = Ui.Text; StartPosition = FormStartPosition.Manual;
        float scale = Math.Max(1f, screen.Bounds.Width / 1920f);
        int width = Math.Min(screen.WorkingArea.Width - 32, (int)(820 * scale));
        int height = Math.Min(screen.WorkingArea.Height - 32, (int)(180 * scale));
        Bounds = new(screen.WorkingArea.Left + (screen.WorkingArea.Width - width) / 2, screen.WorkingArea.Top + 48, width, height);
        var accent = new Panel { Dock = DockStyle.Left, Width = 8, BackColor = remote ? Ui.Cyan : Ui.Green };
        var titleLabel = Ui.Label(title, 27, remote ? Ui.Cyan : Ui.Green, true); titleLabel.Dock = DockStyle.Top; titleLabel.Height = height * 55 / 100;
        var detailLabel = Ui.Label(detail, 13, Ui.Text); detailLabel.Dock = DockStyle.Fill;
        var content = new Panel { Dock = DockStyle.Fill, Padding = new(28, 10, 20, 16) }; content.Controls.Add(detailLabel); content.Controls.Add(titleLabel);
        Controls.Add(content); Controls.Add(accent);
        dismiss.Tick += (_, _) => Close(); dismiss.Start();
        FormClosed += (_, _) => showing.Remove(this);
    }
    public static void ShowNotice(string title, string detail, bool remote)
    {
        foreach (var old in showing.ToArray()) old.Close();
        foreach (var screen in Screen.AllScreens)
        { var toast = new KvmToast(screen, title, detail, remote); showing.Add(toast); toast.Show(); }
    }
    internal static void CloseAll() { foreach (var toast in showing.ToArray()) toast.Close(); }
    protected override void Dispose(bool disposing) { if (disposing) dismiss.Dispose(); base.Dispose(disposing); }
}
