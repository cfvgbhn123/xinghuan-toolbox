using System.Drawing.Drawing2D;

namespace OrbitToolbox;

internal static class SidebarArt
{
    public static GraphicsPath Rounded(RectangleF r,float radius=10)
    {
        var p=new GraphicsPath();float d=radius*2;
        p.AddArc(r.X,r.Y,d,d,180,90);p.AddArc(r.Right-d,r.Y,d,d,270,90);
        p.AddArc(r.Right-d,r.Bottom-d,d,d,0,90);p.AddArc(r.X,r.Bottom-d,d,d,90,90);p.CloseFigure();return p;
    }
    public static void Icon(Graphics g,string name,Color color,float x,float y)
    {
        var state=g.Save();g.TranslateTransform(x,y);
        using var p=new Pen(color,1.6f){StartCap=LineCap.Round,EndCap=LineCap.Round,LineJoin=LineJoin.Round};
        switch(name)
        {
            case "home":g.DrawLines(p,[new(1,9),new(10,2),new(19,9)]);g.DrawLines(p,[new(4,8),new(4,19),new(16,19),new(16,8)]);g.DrawRectangle(p,8,13,4,6);break;
            case "grid":for(int i=0;i<4;i++)g.DrawRectangle(p,2+i%2*10,2+i/2*10,6,6);break;
            case "network":g.DrawEllipse(p,2,2,16,16);g.DrawEllipse(p,7,2,6,16);g.DrawLine(p,2,10,18,10);break;
            case "memo":g.DrawRectangle(p,3,4,14,15);g.DrawLine(p,7,1,7,6);g.DrawLine(p,13,1,13,6);g.DrawLines(p,[new(6,12),new(9,15),new(14,10)]);break;
            case "music":g.DrawLines(p,[new(8,15),new(8,4),new(17,2),new(17,13)]);g.DrawEllipse(p,2,13,6,5);g.DrawEllipse(p,11,11,6,5);break;
            case "chat":g.DrawLines(p,[new(2,3),new(18,3),new(18,14),new(9,14),new(4,18),new(4,14),new(2,14),new(2,3)]);g.DrawLine(p,6,8,14,8);break;
            case "player":g.DrawRectangle(p,1,3,18,14);g.DrawPolygon(p,[new(8,7),new(13,10),new(8,13)]);break;
            case "archive":g.DrawLines(p,[new(1,6),new(1,18),new(19,18),new(19,6),new(10,6),new(8,3),new(1,3),new(1,6)]);break;
            default:
                g.DrawEllipse(p,5,5,10,10);g.DrawEllipse(p,8,8,4,4);
                for(int i=0;i<8;i++){double a=i*Math.PI/4;g.DrawLine(p,10+(float)Math.Cos(a)*7,10+(float)Math.Sin(a)*7,10+(float)Math.Cos(a)*9,10+(float)Math.Sin(a)*9);}break;
        }
        g.Restore(state);
    }
    public static void Text(Graphics g,string text,float size,Color color,RectangleF rect,bool bold=false)
    {
        using var font=new Font("Microsoft YaHei UI",size*96f/72f,bold?FontStyle.Bold:FontStyle.Regular,GraphicsUnit.Pixel);
        using var brush=new SolidBrush(color);
        using var format=new StringFormat{LineAlignment=StringAlignment.Center,Trimming=StringTrimming.EllipsisCharacter,FormatFlags=StringFormatFlags.NoWrap};
        g.DrawString(text,font,brush,rect,format);
    }
}

internal sealed class SidebarButton : Button
{
    readonly string icon;
    readonly Color accent;
    readonly bool primary;
    bool hover,selected;
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool Selected{get=>selected;set{if(selected==value)return;selected=value;Invalidate();}}
    public SidebarButton(string title,string icon,Color accent,bool primary)
    {
        Text=title;AccessibleName=title;this.icon=icon;this.accent=accent;this.primary=primary;
        FlatStyle=FlatStyle.Flat;FlatAppearance.BorderSize=0;BackColor=Ui.Side;Cursor=Cursors.Hand;DoubleBuffered=true;
        MouseEnter+=(_,_)=>{hover=true;Invalidate();};MouseLeave+=(_,_)=>{hover=false;Invalidate();};
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g=e.Graphics;g.Clear(BackColor);g.SmoothingMode=SmoothingMode.AntiAlias;
        float scale=Height/46f;g.ScaleTransform(scale,scale);float w=Width/scale,h=Height/scale;
        using var shape=SidebarArt.Rounded(new(1,1,w-3,h-3),9);
        if(selected)
        {
            using var fill=new LinearGradientBrush(new RectangleF(0,0,w,h),Color.FromArgb(32,56,70),Color.FromArgb(25,36,54),0f);g.FillPath(fill,shape);
            using var border=new Pen(Color.FromArgb(58,87,104));g.DrawPath(border,shape);
            using var marker=new SolidBrush(accent);using var bar=SidebarArt.Rounded(new(1,12,3,h-24),1.5f);g.FillPath(marker,bar);
        }
        else if(hover){using var fill=new SolidBrush(Color.FromArgb(26,35,51));g.FillPath(fill,shape);}
        using(var badge=new SolidBrush(Color.FromArgb(selected?45:hover?28:18,accent)))
        using(var box=SidebarArt.Rounded(new(12,(h-30)/2,30,30),7))g.FillPath(badge,box);
        SidebarArt.Icon(g,icon,selected||hover?accent:Color.FromArgb(160,177,199),17,(h-20)/2);
        SidebarArt.Text(g,Text,10.5f,selected?Ui.Text:primary?Color.FromArgb(202,214,231):Color.FromArgb(163,179,201),new(54,0,w-76,h),selected||primary);
        if(selected){using var dot=new SolidBrush(accent);g.FillEllipse(dot,w-17,h/2-2,4,4);}
        if(Focused && ShowFocusCues){using var focus=new Pen(Ui.Text){DashStyle=DashStyle.Dot};g.DrawPath(focus,shape);}
    }
}

internal sealed class SidebarBrand : Control
{
    public SidebarBrand(){DoubleBuffered=true;BackColor=Ui.Side;AccessibleName="星环工具箱 ORBIT";}
    protected override void OnPaint(PaintEventArgs e)
    {
        var g=e.Graphics;g.Clear(BackColor);g.SmoothingMode=SmoothingMode.AntiAlias;
        float scale=Height/96f;g.ScaleTransform(scale,scale);float w=Width/scale;
        using(var fill=new SolidBrush(Color.FromArgb(25,45,59)))using(var box=SidebarArt.Rounded(new(2,8,40,40),12))g.FillPath(fill,box);
        using(var ring=new Pen(Ui.Cyan,1.8f)){g.DrawEllipse(ring,10,16,24,24);g.DrawArc(ring,15,21,14,14,-70,250);}
        using(var dot=new SolidBrush(Ui.Cyan))g.FillEllipse(dot,30,15,5,5);
        SidebarArt.Text(g,"星环工具箱",14,Ui.Text,new(53,5,w-53,27),true);
        SidebarArt.Text(g,"O R B I T  /  工作空间",7,Ui.Muted,new(54,32,w-54,20));
        using var line=new Pen(Ui.Border);g.DrawLine(line,6,78,w-6,78);
    }
}

internal sealed class SidebarStatus : Control
{
    public SidebarStatus(){DoubleBuffered=true;BackColor=Ui.Side;AccessibleName="后台守护，2 项服务运行中";}
    protected override void OnPaint(PaintEventArgs e)
    {
        var g=e.Graphics;g.Clear(BackColor);g.SmoothingMode=SmoothingMode.AntiAlias;
        float scale=Height/66f;g.ScaleTransform(scale,scale);float w=Width/scale,h=Height/scale;
        using(var fill=new SolidBrush(Color.FromArgb(19,32,41)))using(var box=SidebarArt.Rounded(new(1,4,w-3,h-6),9))g.FillPath(fill,box);
        using(var halo=new SolidBrush(Color.FromArgb(28,Ui.Green)))g.FillEllipse(halo,12,17,14,14);
        using(var dot=new SolidBrush(Ui.Green))g.FillEllipse(dot,16,21,6,6);
        SidebarArt.Text(g,"后台守护",8.5f,Ui.Text,new(34,11,88,23),true);
        SidebarArt.Text(g,"2 项运行中",7.5f,Ui.Green,new(w-78,11,73,23));
        SidebarArt.Text(g,"按需启动工具 · 轻量常驻",7.5f,Ui.Muted,new(15,34,w-20,22));
    }
}
