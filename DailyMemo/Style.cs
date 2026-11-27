using System.Drawing.Drawing2D;

namespace DailyMemo;

internal static class Style
{
    public static readonly Color Bg = Color.FromArgb(12, 16, 26), Paper = Color.FromArgb(22, 29, 44), Text = Color.FromArgb(232, 239, 249), Muted = Color.FromArgb(139, 155, 178),
        Green = Color.FromArgb(34, 152, 124), LightGreen = Color.FromArgb(26, 68, 62), Border = Color.FromArgb(39, 50, 70), Amber = Color.FromArgb(241, 191, 110), Blue = Color.FromArgb(104, 163, 255);
    public static Font Font(float size = 10, FontStyle style = FontStyle.Regular) => new("Microsoft YaHei UI", size, style);
    public static Button Button(string title, EventHandler action, bool primary = false)
    {
        var b = new Button { Text = title, AutoSize = true, Height = 38, MinimumSize = new(90, 38), FlatStyle = FlatStyle.Flat,
            BackColor = primary ? Green : Paper, ForeColor = primary ? Color.White : Text, Font = Font(9.5f), Cursor = Cursors.Hand, Padding = new(12, 4, 12, 4) };
        b.FlatAppearance.BorderColor = primary ? Green : Border; b.Click += action; return b;
    }
    public static GraphicsPath Rounded(Rectangle r, int radius)
    {
        var p = new GraphicsPath(); int d = radius * 2;
        p.AddArc(r.X, r.Y, d, d, 180, 90); p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90); p.AddArc(r.X, r.Bottom - d, d, d, 90, 90); p.CloseFigure(); return p;
    }
    public static Icon Icon()
    {
        using var bmp = new Bitmap(32, 32); using var g = Graphics.FromImage(bmp); g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Color.Transparent); using var b = new SolidBrush(Green); g.FillEllipse(b, 1, 1, 30, 30);
        using var pen = new Pen(Color.White, 3.5f); g.DrawLines(pen, [new(8, 16), new(14, 22), new(24, 10)]);
        var h = bmp.GetHicon(); try { return (Icon)System.Drawing.Icon.FromHandle(h).Clone(); } finally { DestroyIcon(h); }
    }
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr handle);
}

internal sealed class TaskCard : Control
{
    readonly MemoTask task;
    readonly Action<MemoTask> complete;
    readonly Action<MemoTask>? edit;
    readonly Action<MemoTask>? remove;
    public TaskCard(MemoTask item, Action<MemoTask> onComplete, Action<MemoTask>? onEdit = null, Action<MemoTask>? onRemove = null)
    {
        task = item; complete = onComplete; edit = onEdit; remove = onRemove;
        Height = 100; Width = 700; Margin = new(0, 0, 0, 10); Cursor = Cursors.Hand; DoubleBuffered = true; BackColor = Style.Bg;
        AccessibleName = item.Title; AccessibleDescription = "点击左侧方框或右侧按钮切换今日完成状态"; TabStop = true;
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias; bool done = task.Done(DateTime.Now);
        using var paper = new SolidBrush(done ? Color.FromArgb(18, 34, 36) : Style.Paper);
        using var border = new Pen(Style.Border); using var rounded = Style.Rounded(new(0, 0, Width - 1, Height - 1), 12); g.FillPath(paper, rounded); g.DrawPath(border, rounded);
        var check = new Rectangle(20, 35, 26, 26); using var tickPen = new Pen(done ? Style.Green : Color.FromArgb(178, 191, 201), 2);
        using var checkRound = Style.Rounded(check, 6); if (done) { using var fill = new SolidBrush(Style.Green); g.FillPath(fill, checkRound); } else g.DrawPath(tickPen, checkRound);
        if (done) { using var p = new Pen(Color.White, 2.5f); g.DrawLines(p, [new(26, 48), new(31, 53), new(40, 42)]); }
        string badge = task.Timed ? task.TimeText : "每日常驻";
        using var small = Style.Font(9); using var title = Style.Font(11.5f, done ? FontStyle.Regular : FontStyle.Bold);
        TextRenderer.DrawText(g, badge, small, new Rectangle(66, 13, 120, 22), done ? Style.Muted : task.Timed ? Style.Blue : Style.Green, TextFormatFlags.Left);
        int right = Width - 178;
        TextRenderer.DrawText(g, task.Title, title, new Rectangle(64, 36, Math.Max(40, right - 64), 27), done ? Style.Muted : Style.Text, TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine);
        TextRenderer.DrawText(g, task.Note, small, new Rectangle(66, 69, Math.Max(40, right - 66), 22), Style.Muted, TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine);
        string state = done ? "今日已批阅 ✓" : !task.Enabled ? "已暂停" : task.Timed && DateTime.Now.TimeOfDay.TotalMinutes >= task.MinuteOfDay ? "已到点 · 待完成" : task.Timed ? "等待提醒" : "随时处理";
        TextRenderer.DrawText(g, state, small, new Rectangle(Width - 180, 15, 155, 24), done ? Style.Green : state.StartsWith("已到点") ? Style.Amber : Style.Muted, TextFormatFlags.Right);
        var button = new Rectangle(Width - 150, 48, 112, 33); using var bg = new SolidBrush(done ? Color.FromArgb(34, 43, 58) : Style.LightGreen);
        using var path = Style.Rounded(button, 7); g.FillPath(bg, path);
        TextRenderer.DrawText(g, done ? "撤销完成" : "批阅完成", small, button, done ? Style.Muted : Style.Green, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        if (edit != null) TextRenderer.DrawText(g, "⋮", title, new Rectangle(Width - 33, 48, 28, 35), Style.Muted, TextFormatFlags.HorizontalCenter);
    }
    protected override void OnMouseClick(MouseEventArgs e)
    {
        base.OnMouseClick(e);
        if (e.Button == MouseButtons.Right || e.X >= Width - 34)
        {
            if (edit == null) return;
            var menu = new ContextMenuStrip(); menu.Items.Add("编辑事项 / 暂停提醒", null, (_, _) => edit(task));
            if (remove != null) menu.Items.Add("删除事项", null, (_, _) => remove(task)); menu.Closed += (_, _) => menu.Dispose(); menu.Show(this, e.Location); return;
        }
        if (e.X < 58 || e.X >= Width - 178) complete(task);
        else edit?.Invoke(task);
    }
    protected override void OnKeyDown(KeyEventArgs e) { if (e.KeyCode == Keys.Space) { complete(task); e.Handled = true; } base.OnKeyDown(e); }
}
