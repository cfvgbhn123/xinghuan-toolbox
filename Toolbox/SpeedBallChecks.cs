using System.Reflection;

namespace OrbitToolbox;
internal static class SpeedBallChecks
{
    const BindingFlags Private=BindingFlags.Instance|BindingFlags.NonPublic;
    static T Field<T>(object target,string name)=>(T)target.GetType().GetField(name,Private)!.GetValue(target)!;
    static void Call(object target,string name,params object[] args)=>target.GetType().GetMethod(name,Private)!.Invoke(target,args);
    public static int Run()
    {
        var log=new List<string>();int result=0;
        void Check(bool valid,string message){log.Add((valid?"PASS ":"FAIL ")+message);if(!valid)throw new Exception(message);}
        string folder=Path.Combine(Path.GetTempPath(),"OrbitSpeedBall-"+Guid.NewGuid().ToString("N"));
        using var shell=new Shell(false,true,folder);
        shell.Shown+=(_,_)=>
        {
            try
            {
                Check(Field<SpeedBall?>(shell,"speedBall")==null,"Main panel starts without floating ball");
                shell.Close();Application.DoEvents();
                var ball=Field<SpeedBall>(shell,"speedBall");
                Check(!shell.Visible && !shell.IsDisposed && ball.Visible && ball.TopMost && !ball.ShowInTaskbar,"Closing main panel hides to tray and shows layered topmost ball");
                ball.SetRates(1024,2048);
                Check(ball.AccessibleDescription!.Contains(NetSentinel.Units.Rate(1024)) && ball.AccessibleDescription.Contains(NetSentinel.Units.Rate(2048)),"Upload and download rates use existing network units");
                using(var frame=ball.Frame())
                {
                    Check(frame.GetPixel(0,0).A==0 && Math.Abs(frame.GetPixel(76,24).A-38)<=1,"Transparent corners and emblem alpha 0.15");
                    bool green=false;
                    for(int y=50;y<103;y++)for(int x=0;x<frame.Width;x++){var p=frame.GetPixel(x,y);if(p.A>240 && p.G>240 && p.R<20)green=true;}
                    Check(green,"Two green speed lines retain opaque lettering");
                    frame.Save(Path.Combine(AppContext.BaseDirectory,"speed-ball-preview.png"));
                }
                var initial=ball.Location;
                Call(ball,"OnMouseDown",new MouseEventArgs(MouseButtons.Left,1,50,50,0));
                typeof(SpeedBall).GetField("dragStart",Private)!.SetValue(ball,(Point?)new Point(Cursor.Position.X+25,Cursor.Position.Y+25));
                Call(ball,"OnMouseMove",new MouseEventArgs(MouseButtons.Left,0,25,25,0));
                Call(ball,"OnMouseUp",new MouseEventArgs(MouseButtons.Left,1,25,25,0));
                var loaded=new Catalog(folder);
                Check(ball.Location!=initial && loaded.Config.SpeedBallX==ball.Left && loaded.Config.SpeedBallY==ball.Top,"Dragging moves ball and saves position");
                shell.Navigate("settings");Check(!ball.Visible,"Restoring main panel hides ball");
                shell.WindowState=FormWindowState.Minimized;Application.DoEvents();
                Check(!shell.Visible && ball.Visible,"Minimizing shows ball");
                ((ToolStripMenuItem)ball.ContextMenuStrip!.Items[1]).PerformClick();
                Check(!ball.Visible && !new Catalog(folder).Config.SpeedBallEnabled,"Right-click close persists disabled state");
                shell.Navigate("home");shell.Hide();Call(shell,"Tick");
                Check(!ball.Visible,"Later hides and rate ticks do not reopen dismissed ball");
                shell.Navigate("settings");
                static IEnumerable<Control> All(Control root)=>root.Controls.Cast<Control>().SelectMany(c=>new[]{c}.Concat(All(c)));
                var button=All(shell).OfType<Button>().First(b=>b.Text=="开启网速悬浮球");button.PerformClick();
                Check(ball.Visible && new Catalog(folder).Config.SpeedBallEnabled,"Settings button immediately reopens ball and saves enabled state");
                Call(ball,"OnMouseDoubleClick",new MouseEventArgs(MouseButtons.Left,2,50,50,0));
                Check(shell.Visible && Field<string>(shell,"current")=="home" && !ball.Visible,"Double-click returns to main panel");
                shell.Exit();Check(ball.IsDisposed,"Exiting assistant disposes floating ball");
            }
            catch(Exception ex){result=1;log.Add(ex.ToString());shell.Exit();}
        };
        try{Application.Run(shell);return result;}
        finally{File.WriteAllLines(Path.Combine(AppContext.BaseDirectory,"speed-ball-checks.txt"),log);try{Directory.Delete(folder,true);}catch{}}
    }
}
