using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace OrbitToolbox;
internal static class Ui
{
    public static readonly Color Bg = Color.FromArgb(12,16,26), Side = Color.FromArgb(16,21,33), Card = Color.FromArgb(22,29,44), Border = Color.FromArgb(39,50,70), Text = Color.FromArgb(232,239,249), Muted = Color.FromArgb(139,155,178);
    public static readonly Color Cyan = Color.FromArgb(83,218,225), Green = Color.FromArgb(82,220,168), Purple = Color.FromArgb(165,137,255), Blue = Color.FromArgb(104,163,255), Pink = Color.FromArgb(234,143,193), Amber = Color.FromArgb(241,191,110);
    public static Font Font(float size = 10, FontStyle style = FontStyle.Regular) => new("Microsoft YaHei UI", size, style);
    public static Label Label(string text, float size = 10, Color? color = null, bool bold = false) => new() { Text = text, ForeColor = color ?? Text, Font = Font(size, bold ? FontStyle.Bold : FontStyle.Regular), AutoSize = false, TextAlign = ContentAlignment.MiddleLeft };
    public static Button Button(string text, Action click, bool primary = false)
    {
        var b = new Button { Text = text, Font = Font(9), Height = 36, Width = 120, FlatStyle = FlatStyle.Flat, ForeColor = primary ? Bg : Text, BackColor = primary ? Cyan : Card, Cursor = Cursors.Hand, Margin = new(0,0,10,0) };
        b.FlatAppearance.BorderColor = Border; b.FlatAppearance.MouseOverBackColor = primary ? Green : Color.FromArgb(35,48,68); b.Click += (_,_) => click(); return b;
    }
    public static void Skin(Control parent)
    {
        parent.BackColor = Bg; parent.ForeColor = Text;
        foreach(Control c in parent.Controls)
        {
            if (c is TextBox or NumericUpDown or ComboBox or DateTimePicker) { c.BackColor = Card; c.ForeColor = Text; }
            else if(c is Button b) { b.BackColor = Card; b.ForeColor = Text; b.FlatAppearance.BorderColor = Border; }
            else { c.BackColor = Bg; c.ForeColor = c is Label ? Muted : Text; }
            if(c.HasChildren) Skin(c);
        }
    }
    public static Icon CreateIcon()
    {
        using var image = new Bitmap(64,64); using var g = Graphics.FromImage(image); g.SmoothingMode = SmoothingMode.AntiAlias; g.Clear(Color.Transparent);
        using var bg = new SolidBrush(Side); g.FillEllipse(bg,1,1,62,62);
        using var ring = new Pen(Cyan,4); g.DrawEllipse(ring,10,10,44,44);
        using var a = new SolidBrush(Cyan); using var b = new SolidBrush(Purple);
        g.FillRectangle(a,22,22,8,8); g.FillRectangle(b,34,22,8,8); g.FillRectangle(b,22,34,8,8); g.FillRectangle(a,34,34,8,8);
        g.FillEllipse(a,47,7,10,10); var h=image.GetHicon(); try { return (Icon)Icon.FromHandle(h).Clone(); } finally { Native.DestroyIcon(h); }
    }
}
internal sealed class ModuleTile : Button
{
    readonly string heading, detail, badge, glyph;
    readonly Color accent;
    bool hover;
    public ModuleTile(string title,string subtitle,string state,string icon,Color color,Action click)
    {
        heading=title; detail=subtitle; badge=state; glyph=icon; accent=color; Width=280; Height=148; Margin=new(0,0,16,16);
        FlatStyle=FlatStyle.Flat; FlatAppearance.BorderSize=0; BackColor=Ui.Card; Cursor=Cursors.Hand; DoubleBuffered=true;
        AccessibleName=title; AccessibleDescription=subtitle+"，"+state; Click+=(_,_)=>click();
        MouseEnter+=(_,_)=>{hover=true;Invalidate();};MouseLeave+=(_,_)=>{hover=false;Invalidate();};
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g=e.Graphics; g.SmoothingMode=SmoothingMode.AntiAlias; g.Clear(BackColor);
        using var line=new Pen(hover||Focused?accent:Ui.Border);g.DrawRectangle(line,0,0,Width-1,Height-1);
        using var tint=new SolidBrush(Color.FromArgb(35,accent));g.FillRectangle(tint,16,16,38,38);
        using var icon=Ui.Font(20);using var title=Ui.Font(13,FontStyle.Bold);using var small=Ui.Font(9);
        TextRenderer.DrawText(g,glyph,icon,new Rectangle(16,16,38,38),accent,TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter);
        TextRenderer.DrawText(g,badge,small,new Rectangle(64,23,Width-82,25),accent,TextFormatFlags.Right|TextFormatFlags.EndEllipsis);
        TextRenderer.DrawText(g,heading,title,new Rectangle(16,67,Width-32,28),Ui.Text,TextFormatFlags.EndEllipsis);
        TextRenderer.DrawText(g,detail,small,new Rectangle(16,109,Width-32,23),Ui.Muted,TextFormatFlags.EndEllipsis);
    }
}
internal sealed class Hero : Control
{
    public Hero(){DoubleBuffered=true;Height=164;Dock=DockStyle.Top;}
    protected override void OnPaint(PaintEventArgs e)
    {
        var g=e.Graphics;g.SmoothingMode=SmoothingMode.AntiAlias;
        using var gradient=new LinearGradientBrush(ClientRectangle,Color.FromArgb(22,48,64),Color.FromArgb(37,30,61),10f);g.FillRectangle(gradient,ClientRectangle);
        using var thin=new Pen(Color.FromArgb(35,Ui.Cyan),1);int cx=Width-110,cy=Height/2;
        for(int i=0;i<4;i++)g.DrawEllipse(thin,cx-48-i*22,cy-48-i*22,96+i*44,96+i*44);
        using var ring=new Pen(Ui.Cyan,3);g.DrawArc(ring,cx-48,cy-48,96,96,-65,240);
        using var a=Ui.Font(10);using var b=Ui.Font(25,FontStyle.Bold);using var c=Ui.Font(10);
        TextRenderer.DrawText(g,"ORBIT  /  PERSONAL CONTROL CENTER",a,new Point(25,18),Ui.Cyan);
        TextRenderer.DrawText(g,"一处掌控，随时就绪。",b,new Rectangle(22,49,Width-160,48),Ui.Text,TextFormatFlags.EndEllipsis);
        TextRenderer.DrawText(g,"后台守护持续运行 · 常用工具点开即用",c,new Point(25,116),Ui.Muted);
    }
}
internal static class Native
{
    [DllImport("user32.dll")] internal static extern bool DestroyIcon(IntPtr h);
    [DllImport("user32.dll")] internal static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] internal static extern bool ShowWindow(IntPtr h,int cmd);
}
