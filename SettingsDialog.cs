namespace NetSentinel;

internal sealed class SettingsDialog : Form
{
    public Settings Result { get; private set; }
    readonly NumericUpDown down = Number(0.01m, 100000, 2), up = Number(0.01m, 100000, 2), duration = Number(1, 3600), cooldown = Number(5, 86400), retention = Number(1, 365);
    readonly CheckBox notify = new() { Text = "预警时显示系统托盘通知", AutoSize = true, ForeColor = Theme.Text };
    readonly CheckBox startup = new() { Text = "登录 Windows 后以管理员权限常驻托盘", AutoSize = true, ForeColor = Theme.Text };
    readonly bool originalStartup;
    public SettingsDialog(Settings settings, bool embedded = false)
    {
        Result = settings;
        Text = "预警与常驻设置"; ClientSize = new(540, 466); StartPosition = FormStartPosition.CenterParent;
        BackColor = Theme.Bg; ForeColor = Theme.Text; Font = Theme.Font(); FormBorderStyle = FormBorderStyle.FixedDialog; MaximizeBox = false; MinimizeBox = false;
        var table = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new(24), ColumnCount = 2, RowCount = 9 };
        table.ColumnStyles.Add(new(SizeType.Percent, 60)); table.ColumnStyles.Add(new(SizeType.Percent, 40));
        void Row(string label, Control c, int index) { table.RowStyles.Add(new(SizeType.Absolute, 43)); table.Controls.Add(new Label { Text = label, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft }, 0, index); c.Anchor = AnchorStyles.Left; table.Controls.Add(c, 1, index); }
        Row("下载预警阈值（MiB/s）", down, 0); Row("上传预警阈值（MiB/s）", up, 1); Row("连续超限时间（秒）", duration, 2); Row("同方向重复通知间隔（秒）", cooldown, 3); Row("明细日志保留天数", retention, 4);
        down.Value = Math.Clamp((decimal)settings.DownloadMiB, down.Minimum, down.Maximum); up.Value = Math.Clamp((decimal)settings.UploadMiB, up.Minimum, up.Maximum);
        duration.Value = Math.Clamp(settings.SustainSeconds, 1, 3600); cooldown.Value = Math.Clamp(settings.CooldownSeconds, 5, 86400); retention.Value = Math.Clamp(settings.RetentionDays, 1, 365);
        notify.Checked = settings.Notifications;
        if (!embedded) try { originalStartup = Startup.Enabled(); } catch { }
        startup.Visible = !embedded; startup.Checked = originalStartup; startup.AutoCheck = Program.IsAdmin;
        if (!Program.IsAdmin) { startup.Text += "（需管理员）"; startup.ForeColor = Theme.Muted; }
        table.Controls.Add(notify, 0, 5); table.SetColumnSpan(notify, 2); table.RowStyles.Add(new(SizeType.Absolute, 37));
        table.Controls.Add(startup, 0, 6); table.SetColumnSpan(startup, 2); table.RowStyles.Add(new(SizeType.Absolute, 37));
        var note = new Label { Text = "1 MiB/s = 8.39 Mbps。保存后预警持续时间重新计时。\n累计排行保留至手动清零；日志按天自动清理。", ForeColor = Theme.Muted, Dock = DockStyle.Fill };
        table.Controls.Add(note, 0, 7); table.SetColumnSpan(note, 2); table.RowStyles.Add(new(SizeType.Absolute, 56));
        var save = Theme.Button("保存设置", (_, _) => Save(), true); table.Controls.Add(save, 1, 8); Controls.Add(table); AcceptButton = save;
    }
    void Save()
    {
        try { if (startup.Checked != originalStartup) Startup.Set(startup.Checked); }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "自启动设置失败"); return; }
        Result = new Settings { DownloadMiB = (double)down.Value, UploadMiB = (double)up.Value, SustainSeconds = (int)duration.Value, CooldownSeconds = (int)cooldown.Value,
            RetentionDays = (int)retention.Value, Notifications = notify.Checked, AdapterId = Result.AdapterId };
        DialogResult = DialogResult.OK; Close();
    }
    static NumericUpDown Number(decimal min, decimal max, int places = 0) => new() { Minimum = min, Maximum = max, DecimalPlaces = places, Increment = places > 0 ? 0.5m : 1, Width = 135, BackColor = Theme.Panel, ForeColor = Theme.Text };
}
