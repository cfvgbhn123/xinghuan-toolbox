using System.Drawing.Drawing2D;

namespace NetSentinel;

internal static class Theme
{
    public static readonly Color Bg = Color.FromArgb(13, 20, 32), Panel = Color.FromArgb(21, 31, 47), Line = Color.FromArgb(38, 53, 73),
        Text = Color.FromArgb(230, 239, 250), Muted = Color.FromArgb(140, 161, 186), Down = Color.FromArgb(52, 214, 177), Up = Color.FromArgb(99, 162, 255), Warn = Color.FromArgb(255, 181, 84);
    public static Font Font(float size = 10, FontStyle style = FontStyle.Regular) => new("Microsoft YaHei UI", size, style);
    public static Button Button(string text, EventHandler click, bool primary = false)
    {
        var b = new Button { Text = text, AutoSize = true, MinimumSize = new(90, 34), Padding = new(8, 3, 8, 3), FlatStyle = FlatStyle.Flat,
            BackColor = primary ? Color.FromArgb(29, 88, 90) : Panel, ForeColor = Text, Cursor = Cursors.Hand, Font = Font(9) };
        b.FlatAppearance.BorderColor = Line; b.Click += click; return b;
    }
    public static DataGridView Grid()
    {
        var g = new DataGridView { Dock = DockStyle.Fill, BackgroundColor = Panel, BorderStyle = BorderStyle.None,
            ReadOnly = true, AllowUserToAddRows = false, AllowUserToDeleteRows = false, AllowUserToResizeRows = false,
            AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill, RowHeadersVisible = false, SelectionMode = DataGridViewSelectionMode.FullRowSelect,
            MultiSelect = false, EnableHeadersVisualStyles = false, GridColor = Line, Font = Font(9), RowTemplate = { Height = 34 },
            ColumnHeadersHeight = 38, ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing };
        g.DefaultCellStyle.BackColor = Panel; g.DefaultCellStyle.ForeColor = Text;
        g.DefaultCellStyle.SelectionBackColor = Color.FromArgb(37, 64, 86); g.DefaultCellStyle.SelectionForeColor = Text;
        g.DefaultCellStyle.Padding = new Padding(8, 0, 0, 0);
        g.ColumnHeadersDefaultCellStyle.BackColor = Color.FromArgb(28, 42, 61); g.ColumnHeadersDefaultCellStyle.ForeColor = Muted;
        g.ColumnHeadersDefaultCellStyle.Font = Font(9, FontStyle.Bold); g.ColumnHeadersDefaultCellStyle.Padding = new Padding(8, 0, 0, 0);
        g.CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal; g.ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.None;
        g.DataError += (_, e) => e.ThrowException = false;
        return g;
    }
    public static void Column(DataGridView g, string title, float weight = 100)
    {
        g.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = title, FillWeight = weight, SortMode = DataGridViewColumnSortMode.NotSortable });
    }
}
internal sealed class MetricCard(string title, Color accent) : Control
{
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public string Value { get; set; } = "—";
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public string Detail { get; set; } = "等待采样";
    public MetricCard() : this("", Theme.Down) { }
    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.Clear(Theme.Panel);
        using var stripe = new SolidBrush(accent); e.Graphics.FillRectangle(stripe, 0, 0, 3, Height);
        using var small = Theme.Font(9);
        float valueSize = 24;
        while (valueSize > 13)
        {
            using var measured = Theme.Font(valueSize, FontStyle.Bold);
            if (TextRenderer.MeasureText(Value, measured).Width <= Width - 25) break;
            valueSize--;
        }
        using var big = Theme.Font(valueSize, FontStyle.Bold);
        TextRenderer.DrawText(e.Graphics, title, small, new Rectangle(17, 12, Width - 25, 22), Theme.Muted, TextFormatFlags.EndEllipsis);
        TextRenderer.DrawText(e.Graphics, Value, big, new Rectangle(14, 34, Width - 20, 45), accent, TextFormatFlags.EndEllipsis);
        TextRenderer.DrawText(e.Graphics, Detail, small, new Rectangle(17, 85, Width - 25, 24), Theme.Muted, TextFormatFlags.EndEllipsis);
    }
    protected override void OnCreateControl() { base.OnCreateControl(); DoubleBuffered = true; }
}
internal sealed class TrafficChart : Control
{
    readonly Queue<(double down, double up)> points = new();
    public void Add(double down, double up) { points.Enqueue((down, up)); while (points.Count > 120) points.Dequeue(); Invalidate(); }
    public TrafficChart() { DoubleBuffered = true; BackColor = Theme.Panel; }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics; g.Clear(Theme.Panel); g.SmoothingMode = SmoothingMode.AntiAlias;
        using var font = Theme.Font(9); using var line = new Pen(Theme.Line);
        using var heading = Theme.Font(10, FontStyle.Bold);
        TextRenderer.DrawText(g, "流量走势", heading, new Point(16, 10), Theme.Text);
        TextRenderer.DrawText(g, "● 下载     ● 上传       最近 120 次采样", font, new Point(Math.Max(155, Width - 310), 12), Theme.Muted);
        var plot = new RectangleF(100, 43, Math.Max(1, Width - 120), Math.Max(1, Height - 68));
        double max = Math.Max(1024, points.Select(p => Math.Max(p.down, p.up)).DefaultIfEmpty(0).Max() * 1.2);
        for (int i = 0; i <= 3; i++)
        {
            float y = plot.Top + plot.Height * i / 3;
            g.DrawLine(line, plot.Left, y, plot.Right, y);
            using var axis = Theme.Font(8);
            TextRenderer.DrawText(g, Units.Bytes(max * (3 - i) / 3), axis, new Rectangle(3, (int)y - 9, 91, 20), Theme.Muted, TextFormatFlags.Right);
        }
        var arr = points.ToArray();
        Draw(arr.Select(p => p.down).ToArray(), Theme.Down); Draw(arr.Select(p => p.up).ToArray(), Theme.Up);
        TextRenderer.DrawText(g, "较早", font, new Point((int)plot.Left, Height - 22), Theme.Muted);
        TextRenderer.DrawText(g, "现在", font, new Point(Width - 53, Height - 22), Theme.Muted);
        void Draw(double[] values, Color color)
        {
            if (values.Length < 2) return;
            var pts = values.Select((v, i) => new PointF(plot.Right - (values.Length - 1 - i) * plot.Width / 119, plot.Bottom - (float)(v / max) * plot.Height)).ToArray();
            using var pen = new Pen(color, 2); g.DrawLines(pen, pts);
        }
    }
}
