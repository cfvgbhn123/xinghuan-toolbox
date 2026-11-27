namespace DailyMemo;

internal sealed class TaskEditor : Form
{
    readonly TextBox title = new() { Width = 360, MaxLength = 100 };
    readonly TextBox note = new() { Width = 360, MaxLength = 300, Multiline = true, Height = 65 };
    readonly ComboBox kind = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 220 };
    readonly DateTimePicker time = new() { Format = DateTimePickerFormat.Custom, CustomFormat = "HH:mm", ShowUpDown = true, Width = 130 };
    readonly CheckBox enabled = new() { Text = "启用此事项", AutoSize = true };
    public MemoTask Result { get; }
    public TaskEditor(MemoTask? item)
    {
        Result = item ?? new MemoTask(); Text = item == null ? "新增每日事项" : "编辑每日事项"; Font = Style.Font(); BackColor = Style.Bg; ForeColor = Style.Text;
        ClientSize = new(430, 410); StartPosition = FormStartPosition.CenterParent; FormBorderStyle = FormBorderStyle.FixedDialog; MaximizeBox = false; MinimizeBox = false;
        kind.Items.AddRange(["每日常驻 · 不设到点提醒", "到点提醒 · 每天固定时间"]); kind.SelectedIndex = Result.Timed ? 1 : 0;
        title.Text = Result.Title; note.Text = Result.Note; time.Value = DateTime.Today.AddMinutes(Result.MinuteOfDay); enabled.Checked = Result.Enabled;
        var panel = new FlowLayoutPanel { Dock = DockStyle.Fill, Padding = new(26, 18, 20, 18), FlowDirection = FlowDirection.TopDown, WrapContents = false };
        void Label(string text) => panel.Controls.Add(new Label { Text = text, AutoSize = true, Margin = new(0, 7, 0, 5), ForeColor = Style.Muted });
        Label("事项名称"); panel.Controls.Add(title); Label("事项类型"); panel.Controls.Add(kind); panel.Controls.Add(time);
        Label("备注 / 操作提示"); panel.Controls.Add(note); panel.Controls.Add(enabled);
        var save = Style.Button("保存事项", (_, _) => Save(), true); save.Margin = new(0, 12, 0, 0); panel.Controls.Add(save); Controls.Add(panel); AcceptButton = save;
        kind.SelectedIndexChanged += (_, _) => time.Enabled = kind.SelectedIndex == 1; time.Enabled = Result.Timed;
    }
    void Save()
    {
        if (string.IsNullOrWhiteSpace(title.Text)) { MessageBox.Show(this, "请填写事项名称。", "每日备忘"); return; }
        Result.Title = title.Text.Trim(); Result.Note = note.Text.Trim(); Result.Timed = kind.SelectedIndex == 1; Result.MinuteOfDay = time.Value.Hour * 60 + time.Value.Minute; Result.Enabled = enabled.Checked;
        Result.LastReminder = null; Result.SnoozedUntil = null; DialogResult = DialogResult.OK; Close();
    }
}

internal sealed class Preferences : Form
{
    public Preferences(MemoData data)
    {
        Text = "提醒设置"; ClientSize = new(440, 310); StartPosition = FormStartPosition.CenterParent; Font = Style.Font(); BackColor = Style.Bg;
        FormBorderStyle = FormBorderStyle.FixedDialog; MaximizeBox = false; MinimizeBox = false;
        var panel = new FlowLayoutPanel { Dock = DockStyle.Fill, Padding = new(26), FlowDirection = FlowDirection.TopDown, WrapContents = false };
        panel.Controls.Add(new Label { Text = "未完成事项的重复提醒间隔（分钟）", AutoSize = true });
        var repeat = new NumericUpDown { Minimum = 1, Maximum = 1440, Value = data.RepeatMinutes, Width = 120, Margin = new(0, 10, 0, 14) }; panel.Controls.Add(repeat);
        var sound = new CheckBox { Text = "提醒时播放提示音", Checked = data.Sound, AutoSize = true }; panel.Controls.Add(sound);
        var popup = new CheckBox { Text = "显示右下角事项提醒卡片", Checked = data.Popup, AutoSize = true }; panel.Controls.Add(popup);
        panel.Controls.Add(new Label { Text = "登录启动与后台状态请在主控制台查看。\n完成后当天停止提醒，第二天自动恢复待办。", AutoSize = true, ForeColor = Style.Muted, Margin = new(0, 14, 0, 12) });
        panel.Controls.Add(Style.Button("保存设置", (_, _) => { data.RepeatMinutes = (int)repeat.Value; data.Sound = sound.Checked; data.Popup = popup.Checked; DialogResult = DialogResult.OK; Close(); }, true)); Controls.Add(panel);
    }
}
