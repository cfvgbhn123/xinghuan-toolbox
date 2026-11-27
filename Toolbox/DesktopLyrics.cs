using System.Drawing.Drawing2D;

namespace OrbitToolbox;

internal sealed class DesktopLyrics : Form
{
    string song="星环音乐",line="纯音乐 敬请欣赏";
    Point? dragStart;
    Point origin;
    bool dragged;
    public event Action? OpenMusicRequested;
    public event Action? Dismissed;
    internal string CurrentLine=>line;
    public DesktopLyrics()
    {
        Text="星环音乐 · 桌面歌词";FormBorderStyle=FormBorderStyle.None;
        ShowInTaskbar=false;TopMost=true;Opacity=1;
        BackColor=Color.FromArgb(1,1,1);TransparencyKey=BackColor;
        DoubleBuffered=true;AutoScaleMode=AutoScaleMode.Dpi;ClientSize=new(760,116);
        StartPosition=FormStartPosition.Manual;
        var area=Screen.PrimaryScreen!.WorkingArea;
        Location=new(area.Left+(area.Width-Width)/2,area.Bottom-Height-58);
        SetStyle(ControlStyles.StandardClick|ControlStyles.StandardDoubleClick,true);
        AccessibleName="星环音乐悬浮歌词；双击打开音乐栏目，拖动移动位置";
    }
    protected override bool ShowWithoutActivation=>true;
    protected override CreateParams CreateParams { get { var p=base.CreateParams;p.ExStyle|=0x80;return p; } }
    internal void SetLyric(string title,string text)
    {
        text=string.IsNullOrWhiteSpace(text)?"纯音乐 敬请欣赏":text.Trim();
        if(song==title && line==text)return;song=title;line=text;AccessibleDescription=title+" · "+text;Invalidate();
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);var g=e.Graphics;g.SmoothingMode=SmoothingMode.AntiAlias;
        float s=DeviceDpi/96f;
        using var titleFont=Ui.Font(9);using var lyricFont=Ui.Font(21,FontStyle.Bold);using var hintFont=Ui.Font(7);
        TextRenderer.DrawText(g,song,titleFont,new Rectangle((int)(18*s),(int)(8*s),Width-(int)(58*s),(int)(23*s)),Ui.Muted,TextFormatFlags.EndEllipsis|TextFormatFlags.VerticalCenter);
        TextRenderer.DrawText(g,"×",titleFont,new Rectangle(Width-(int)(34*s),0,(int)(34*s),(int)(32*s)),Ui.Muted,TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter);
        var rect=new Rectangle((int)(16*s),(int)(30*s),Width-(int)(32*s),Height-(int)(55*s));
        // Dark strokes keep the floating letters readable over both light and dark desktops.
        var flags=TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter|TextFormatFlags.EndEllipsis|TextFormatFlags.NoPrefix;
        int stroke=Math.Max(1,(int)(2*s));
        for(int x=-stroke;x<=stroke;x++)for(int y=-stroke;y<=stroke;y++)
            if(x*x+y*y<=stroke*stroke){var outline=rect;outline.Offset(x,y);TextRenderer.DrawText(g,line,lyricFont,outline,Color.Black,flags);}
        TextRenderer.DrawText(g,line,lyricFont,rect,Ui.Cyan,flags);
        TextRenderer.DrawText(g,"拖动移动  ·  双击返回星环音乐",hintFont,new Rectangle(0,Height-(int)(23*s),Width,(int)(20*s)),Ui.Muted,TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter);
    }
    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if(e.Button!=MouseButtons.Left)return;
        if(e.X>=Width-34*DeviceDpi/96 && e.Y<32*DeviceDpi/96){Hide();Dismissed?.Invoke();return;}
        if(e.Clicks>1)return;
        dragStart=Cursor.Position;origin=Location;dragged=false;Capture=true;
    }
    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);if(dragStart is not {} start || e.Button!=MouseButtons.Left)return;
        var point=Cursor.Position;var delta=new Size(point.X-start.X,point.Y-start.Y);
        if(!dragged && Math.Abs(delta.Width)+Math.Abs(delta.Height)<6)return;
        dragged=true;Location=origin+delta;
    }
    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);dragStart=null;Capture=false;
        var area=Screen.FromPoint(Location).WorkingArea;
        Location=new(Math.Clamp(Left,area.Left,Math.Max(area.Left,area.Right-Width)),Math.Clamp(Top,area.Top,Math.Max(area.Top,area.Bottom-Height)));
    }
    protected override void OnMouseDoubleClick(MouseEventArgs e)
    {
        base.OnMouseDoubleClick(e);
        if(e.Button==MouseButtons.Left && e.X<Width-34*DeviceDpi/96)OpenMusicRequested?.Invoke();
    }
    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if(e.CloseReason==CloseReason.UserClosing){e.Cancel=true;Hide();Dismissed?.Invoke();}base.OnFormClosing(e);
    }
}
