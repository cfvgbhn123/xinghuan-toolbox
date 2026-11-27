namespace DailyMemo;

internal sealed class ReminderWindow : Form
{
    readonly List<MemoTask> tasks;
    readonly Action<MemoTask> complete;
    readonly FlowLayoutPanel rows = new() { Dock = DockStyle.Fill, AutoScroll = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new(12) };
    public ReminderWindow(List<MemoTask> items, Action<MemoTask> onComplete, Action<List<MemoTask>> snooze, Action open)
    {
        tasks = items; complete = onComplete; Text = "每日备忘 · 到点提醒"; Font = Style.Font(); BackColor = Style.Bg; ForeColor = Style.Text;
        TopMost = true; ShowInTaskbar = false; FormBorderStyle = FormBorderStyle.FixedToolWindow; ClientSize = new(420, Math.Min(460, 125 + tasks.Count * 74)); StartPosition = FormStartPosition.Manual;
        var area = Screen.PrimaryScreen!.WorkingArea; Location = new(area.Right - Width - 18, area.Bottom - Height - 18);
        var header = new Label { Text = "◷ 到时间了，处理后点“完成”", Height = 48, Dock = DockStyle.Top, Padding = new(14), Font = Style.Font(11, FontStyle.Bold), ForeColor = Style.Green };
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 55, Padding = new(12, 5, 8, 5) };
        buttons.Controls.Add(Style.Button("10 分钟后提醒", (_, _) => { snooze(tasks.Where(t => !t.Done(DateTime.Now)).ToList()); Close(); }));
        buttons.Controls.Add(Style.Button("打开备忘录", (_, _) => { open(); Close(); })); Controls.Add(rows); Controls.Add(header); Controls.Add(buttons); RefreshItems();
    }
    public void RefreshItems()
    {
        if (IsDisposed) return;
        foreach (Control control in rows.Controls.Cast<Control>().ToList()) control.Dispose(); rows.Controls.Clear();
        foreach (var task in tasks.Where(t => !t.Done(DateTime.Now) && t.Enabled))
        {
            var panel = new Panel { Width = 365, Height = 66, BackColor = Style.Paper, Margin = new(0, 0, 0, 8) };
            var title = new Label { Text = task.TimeText + "  " + task.Title, AutoEllipsis = true, Width = 267, Height = 60, Padding = new(8), TextAlign = ContentAlignment.MiddleLeft };
            var done = Style.Button("完成", (_, _) => { complete(task); RefreshItems(); }, true); done.AutoSize = false; done.Padding = new Padding(0); done.MinimumSize = new(70, 34); done.Size = new(70, 34); done.Location = new(285, 16);
            panel.Controls.Add(title); panel.Controls.Add(done); rows.Controls.Add(panel);
        }
        if (rows.Controls.Count == 0 && Visible) Close();
    }
}
