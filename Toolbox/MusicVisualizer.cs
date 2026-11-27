using System.Drawing.Drawing2D;

namespace OrbitToolbox;

internal sealed class MusicVisualizer : Control
{
    readonly System.Windows.Forms.Timer animation=new(){Interval=33};
    readonly MusicSpectrum spectrum=new();
    readonly float[] values=new float[32],levels=new float[32],peaks=new float[32];
    readonly Func<bool> isPlaying;
    bool active,capturing;
    float angle;
    long lastFrame=Environment.TickCount64;
    public MusicVisualizer(Func<bool> playing)
    {
        isPlaying=playing;DoubleBuffered=true;BackColor=Ui.Bg;
        AccessibleName="旋转唱片与系统输出频谱";
        animation.Tick+=(_,_)=>Advance();
    }
    protected override void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        UpdateAnimation();
    }
    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        // Adding a new, already-visible control to a shown shell does not raise VisibleChanged.
        UpdateAnimation();
    }
    protected override void OnHandleDestroyed(EventArgs e)
    {
        animation.Stop();spectrum.Stop();capturing=false;
        base.OnHandleDestroyed(e);
    }
    internal void UpdateAnimation()
    {
        if(IsHandleCreated && Visible && FindForm() is {Visible:true}){lastFrame=Environment.TickCount64;animation.Start();}
        else{animation.Stop();spectrum.Stop();capturing=false;}
    }
    void Advance()
    {
        if(!Visible || FindForm() is not {Visible:true}){UpdateAnimation();return;}
        long tick=Environment.TickCount64;float elapsed=Math.Clamp((tick-lastFrame)/1000f,0,0.1f);lastFrame=tick;
        active=isPlaying();
        if(active)
        {
            angle=(angle+elapsed*36)%360;
            if(!capturing)capturing=spectrum.Start();
            spectrum.Read(values);
        }
        else
        {
            if(capturing){spectrum.Stop();capturing=false;}
            Array.Clear(values);
        }
        for(int i=0;i<levels.Length;i++){levels[i]=Math.Max(values[i],levels[i]-elapsed*1.8f);peaks[i]=Math.Max(levels[i],peaks[i]-elapsed*0.4f);}
        Invalidate();
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);var g=e.Graphics;g.SmoothingMode=SmoothingMode.AntiAlias;
        float scale=DeviceDpi/96f;float pad=12*scale;
        float diameter=Math.Min(Height-24*scale,150*scale);
        if(diameter<30 || Width<100)return;
        float discX=Width-diameter-pad,discY=(Height-diameter)/2;
        DrawDisc(g,new RectangleF(discX,discY,diameter,diameter));
        var panel=new RectangleF(pad,12*scale,discX-2*pad,Height-24*scale);
        if(panel.Width<95*scale)return;
        using var bg=new SolidBrush(Color.FromArgb(12,20,30));g.FillRectangle(bg,panel);
        using var border=new Pen(Color.FromArgb(50,71,91));g.DrawRectangle(border,panel.X,panel.Y,panel.Width,panel.Height);
        using var font=Ui.Font(8);using var small=Ui.Font(7);
        using var ink=new SolidBrush(Ui.Muted);using var bright=new SolidBrush(Ui.Cyan);
        g.DrawString("频谱仪  /  SPECTRUM",font,ink,panel.X+10*scale,panel.Y+8*scale);
        string state=spectrum.Error!=null?"设备不可用":active?"● LIVE":"○ 待机";
        var size=g.MeasureString(state,small);g.DrawString(state,small,active?bright:ink,panel.Right-size.Width-8*scale,panel.Y+9*scale);
        float left=panel.X+10*scale,right=panel.Right-10*scale,top=panel.Y+34*scale,bottom=panel.Bottom-24*scale;
        float height=bottom-top;if(height<10)return;
        using var gridPen=new Pen(Color.FromArgb(26,47,60));
        for(int i=0;i<=4;i++){float y=top+height*i/4;g.DrawLine(gridPen,left,y,right,y);}
        for(int i=0;i<=8;i++){float x=left+(right-left)*i/8;g.DrawLine(gridPen,x,top,x,bottom);}
        g.SmoothingMode=SmoothingMode.None;
        float step=(right-left)/levels.Length;
        using var gradient=new LinearGradientBrush(new PointF(0,top),new PointF(0,bottom),Ui.Purple,Ui.Cyan);
        for(int i=0;i<levels.Length;i++)
        {
            float x=left+i*step,w=Math.Max(1,step-2*scale),h=Math.Max(2*scale,levels[i]*height);
            g.FillRectangle(gradient,x,bottom-h,w,h);
            if(peaks[i]>0.02f)g.FillRectangle(bright,x,bottom-peaks[i]*height,w,2*scale);
        }
        for(float y=bottom-3*scale;y>top;y-=5*scale)g.DrawLine(gridPen,left,y,right,y);
        g.SmoothingMode=SmoothingMode.AntiAlias;
        g.DrawString("40 Hz",small,ink,left,panel.Bottom-19*scale);
        string label="系统输出 · "+(spectrum.Error!=null?"频谱暂不可用":"16 kHz");
        var labelSize=g.MeasureString(label,small);g.DrawString(label,small,ink,right-labelSize.Width,panel.Bottom-19*scale);
    }
    void DrawDisc(Graphics g,RectangleF disc)
    {
        float cx=disc.X+disc.Width/2,cy=disc.Y+disc.Height/2;
        using var shadow=new SolidBrush(Color.FromArgb(6,9,16));g.FillEllipse(shadow,disc.X-4,disc.Y+4,disc.Width+8,disc.Height+2);
        using var vinyl=new LinearGradientBrush(disc,Color.FromArgb(51,55,70),Color.FromArgb(10,13,22),45);g.FillEllipse(vinyl,disc);
        using var groove=new Pen(Color.FromArgb(57,65,79),0.7f);
        for(float r=0.45f;r>0.19f;r-=0.025f)g.DrawEllipse(groove,cx-disc.Width*r,cy-disc.Height*r,disc.Width*r*2,disc.Height*r*2);
        var saved=g.Save();g.TranslateTransform(cx,cy);g.RotateTransform(angle);
        using var sheen=new Pen(Color.FromArgb(70,140,160,180),disc.Width*0.06f);
        g.DrawArc(sheen,-disc.Width*.39f,-disc.Height*.39f,disc.Width*.78f,disc.Height*.78f,205,32);
        g.DrawArc(sheen,-disc.Width*.39f,-disc.Height*.39f,disc.Width*.78f,disc.Height*.78f,25,32);
        float label=disc.Width*.35f;var rect=new RectangleF(-label/2,-label/2,label,label);
        using var paper=new LinearGradientBrush(rect,Ui.Purple,Ui.Cyan,60);g.FillEllipse(paper,rect);
        using var text=new SolidBrush(Color.FromArgb(20,23,38));using var font=Ui.Font(8,FontStyle.Bold);
        using var format=new StringFormat{Alignment=StringAlignment.Center,LineAlignment=StringAlignment.Center};g.DrawString("ORBIT",font,text,new RectangleF(-label/2,-label*.36f,label,label*.35f),format);
        g.FillEllipse(shadow,-3,-3,6,6);g.Restore(saved);
        using var outline=new Pen(Color.FromArgb(85,105,127));g.DrawEllipse(outline,disc);
        // Tonearm sits on the record while playing, and lifts when paused.
        float pivot=disc.Right-3,py=disc.Top+8;
        using var arm=new Pen(Ui.Muted,3){StartCap=LineCap.Round,EndCap=LineCap.Round};
        float endX=cx+disc.Width*(active?.22f:.4f),endY=cy+disc.Height*.23f;
        g.DrawLines(arm,[new PointF(pivot,py),new PointF(pivot-7,cy-5),new PointF(endX,endY)]);
        using var head=new SolidBrush(Ui.Cyan);g.FillEllipse(head,endX-3,endY-3,6,10);
    }
    protected override void Dispose(bool disposing)
    {
        if(disposing){animation.Stop();animation.Dispose();spectrum.Dispose();}base.Dispose(disposing);
    }
}
