using System.Reflection;

namespace OrbitToolbox;
internal static class DesktopLyricChecks
{
    const BindingFlags Private=BindingFlags.Instance|BindingFlags.NonPublic;
    static T Field<T>(object target,string name)=>(T)target.GetType().GetField(name,Private)!.GetValue(target)!;
    static void Set(object target,string name,object? value)=>target.GetType().GetField(name,Private)!.SetValue(target,value);
    static void Call(object target,string name,params object[] args)=>target.GetType().GetMethod(name,Private)!.Invoke(target,args);
    public static int Run()
    {
        var log=new List<string>();int result=0;
        void Check(bool valid,string message){log.Add((valid?"PASS ":"FAIL ")+message);if(!valid)throw new Exception(message);}
        string folder=Path.Combine(Path.GetTempPath(),"OrbitDesktopLyrics-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(folder);
        using var shell=new Shell(false,true,folder);
        shell.Shown+=(_,_)=>
        {
            try
            {
                shell.Navigate("music");var page=Field<MusicPage>(shell,"musicPage");
                Check(!Field<bool>(page,"desktopLyricsEnabled") && Field<DesktopLyrics?>(page,"desktopLyrics")==null,"Desktop lyrics default to off and no floating window is created");
                var track=new MusicTrack("local","test.wav","测试歌曲","星环音乐","",100,"");
                Set(page,"playing",track);Set(page,"currentTrack",track);Set(page,"resource",new PlayResource("test.wav","available","test",100,30));
                Call(page,"ShowDesktopLyrics");Check(Field<DesktopLyrics?>(page,"desktopLyrics")==null,"Starting playback does not enable desktop lyrics by default");
                // Enable production overlay behavior in the otherwise isolated shell.
                Set(page,"test",false);Call(page,"ToggleDesktopLyrics");Call(page,"UpdateLyric",0d);
                var overlay=Field<DesktopLyrics>(page,"desktopLyrics");
                Check(overlay.Visible && overlay.TopMost && overlay.Opacity==1 && overlay.TransparencyKey==overlay.BackColor && !overlay.ShowInTaskbar,"Button opens an always-on-top window with a fully transparent background");
                Check(overlay.CurrentLine=="纯音乐 敬请欣赏","Missing lyrics show the requested exact fallback");
                Set(page,"lyrics",new LyricLine[]{new(30,"第一句歌词"),new(31,"第二句歌词")});Call(page,"UpdateLyric",1d);
                Check(overlay.CurrentLine=="第二句歌词","Floating lyrics follow playback time including platform clip offset");
                Call(page,"UpdateLyric",0d);Check(overlay.CurrentLine=="第一句歌词","Seeking backward restores the earlier lyric instead of stale text");
                shell.Navigate("home");shell.Hide();
                Check(overlay.Visible,"Floating lyrics remain visible when main window hides or switches pages");
                Call(overlay,"OnMouseDoubleClick",new MouseEventArgs(MouseButtons.Left,2,100,40,0));
                Check(shell.Visible && Field<string>(shell,"current")=="music" && shell.WindowState==FormWindowState.Normal,"Double-click restores the main window and navigates directly to music");
                using(var image=new Bitmap(overlay.Width,overlay.Height)){overlay.DrawToBitmap(image,new(Point.Empty,overlay.Size));Check(image.GetPixel(0,0).ToArgb()==overlay.TransparencyKey.ToArgb() && image.GetPixel(overlay.Width/2,overlay.Height-1).ToArgb()==overlay.TransparencyKey.ToArgb(),"Background and former border use only the transparent color key");image.Save(Path.Combine(AppContext.BaseDirectory,"desktop-lyrics-preview.png"));}
                Set(page,"lyrics",new LyricLine[]{new(0,"   ")});Call(page,"UpdateLyric",0d);Check(overlay.CurrentLine=="纯音乐 敬请欣赏","Whitespace-only lyrics also use the instrumental fallback");
                Call(overlay,"OnMouseDown",new MouseEventArgs(MouseButtons.Left,1,overlay.Width-5,5,0));
                Check(!overlay.Visible && !Field<bool>(page,"desktopLyricsEnabled"),"Closing the floating panel turns the toggle off");
                Call(page,"ShowDesktopLyrics");Check(!overlay.Visible,"Subsequent playback updates do not reopen a dismissed panel");
                Call(page,"ToggleDesktopLyrics");Check(overlay.Visible,"The music-page toggle can reopen the floating panel");
                page.Dispose();Check(overlay.IsDisposed,"Releasing the music module disposes its floating window");
            }
            catch(Exception ex){result=1;log.Add(ex.ToString());}
            finally{shell.Exit();}
        };
        try{Application.Run(shell);return result;}
        finally{File.WriteAllLines(Path.Combine(AppContext.BaseDirectory,"desktop-lyric-checks.txt"),log);try{Directory.Delete(folder,true);}catch{}}
    }
}
