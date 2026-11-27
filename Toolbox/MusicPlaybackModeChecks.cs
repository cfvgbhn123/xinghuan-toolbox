using System.Reflection;

namespace OrbitToolbox;
internal static class MusicPlaybackModeChecks
{
    const BindingFlags Private=BindingFlags.Instance|BindingFlags.NonPublic;
    static T Field<T>(MusicPage p,string name)=>(T)typeof(MusicPage).GetField(name,Private)!.GetValue(p)!;
    static object? Call(MusicPage p,string name,params object?[] args)=>typeof(MusicPage).GetMethod(name,Private)!.Invoke(p,args);
    public static int Run()
    {
        string folder=Path.Combine(Path.GetTempPath(),"OrbitModes-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(folder);
        var log=new List<string>();int result=0;
        void Check(bool valid,string message){log.Add((valid?"PASS ":"FAIL ")+message);if(!valid)throw new Exception(message);}
        var tracks=Enumerable.Range(0,3).Select(i=>new MusicTrack("local",Path.Combine(folder,i+".wav"),"播放模式测试 "+i,"静音测试","",1,"")).ToList();
        foreach(var track in tracks)using(var w=new BinaryWriter(File.Create(track.Id)))
        {
            int bytes=22050*2;w.Write("RIFF"u8);w.Write(36+bytes);w.Write("WAVEfmt "u8);w.Write(16);w.Write((short)1);w.Write((short)1);w.Write(22050);w.Write(44100);w.Write((short)2);w.Write((short)16);w.Write("data"u8);w.Write(bytes);w.Write(new byte[bytes]);
        }
        var order=new MusicPlaybackOrder();
        Check(order.Next(tracks,tracks[2].Key,MusicPlaybackMode.ListLoop,1,true)==tracks[0],"Sequential playback wraps from last song to first");
        Check(order.Next(tracks,tracks[0].Key,MusicPlaybackMode.ListLoop,-1,false)==tracks[2],"Previous wraps from first song to last");
        Check(order.Next(tracks,tracks[1].Key,MusicPlaybackMode.SingleLoop,1,true)==tracks[1],"Single repeat replays the same song at natural completion");
        Check(order.Next(tracks,tracks[1].Key,MusicPlaybackMode.SingleLoop,1,false)==tracks[2],"Manual next still changes songs in single repeat");
        Check(order.Next(tracks,tracks[1].Key,MusicPlaybackMode.SingleLoop,-1,false)==tracks[0],"Manual previous still changes songs in single repeat");
        var seen=new HashSet<string>{tracks[0].Key};var current=tracks[0];var prior=current;
        for(int i=0;i<2;i++){prior=current;current=order.Next(tracks,current.Key,MusicPlaybackMode.Shuffle,1,true)!;Check(seen.Add(current.Key),"Shuffle avoids repetitions until every song has played ("+i+")");}
        var back=order.Next(tracks,current.Key,MusicPlaybackMode.Shuffle,-1,false)!;
        Check(back==prior && order.Next(tracks,back.Key,MusicPlaybackMode.Shuffle,1,false)==current,"Shuffle previous and next follow actual playback history");
        var next=order.Next(tracks,current.Key,MusicPlaybackMode.Shuffle,1,true)!;Check(next.Key!=current.Key,"Next shuffle cycle avoids immediately repeating its last song");
        Check(order.Next([tracks[0]],tracks[0].Key,MusicPlaybackMode.Shuffle,1,true)==tracks[0] && order.Next([],null,MusicPlaybackMode.ListLoop,1,true)==null,"Single-song and empty queues are handled safely");
        var store=new MusicLibraryStore(folder);store.Save(new(){LastSearchResults=tracks,PlaybackMode=(MusicPlaybackMode)99});Check(store.Load().PlaybackMode==MusicPlaybackMode.ListLoop,"Invalid saved mode falls back to sequential loop");
        using var form=new Form{ClientSize=new(1420,850),ShowInTaskbar=false,Text="播放模式验证"};using var page=new MusicPage(folder);form.Controls.Add(page);
        using var timer=new System.Windows.Forms.Timer{Interval=80};int ticks=0,stage=0;double maxPosition=0;
        var audio=Field<AudioEngine>(page,"audio");audio.Volume(0);
        form.Shown+=async(_,_)=>
        {
            try
            {
                Check(Field<ComboBox>(page,"playbackMode").SelectedIndex==0,"Playback controls show the restored default mode");
                typeof(MusicPage).GetField("queue",Private)!.SetValue(page,tracks);
                await (Task)Call(page,"Play",tracks[2])!;timer.Start();
            }
            catch(Exception ex){result=1;log.Add(ex.ToString());form.Close();}
        };
        timer.Tick+=async(_,_)=>
        {
            timer.Stop();
            try
            {
                if(++ticks>150)throw new Exception("Timed out waiting for actual Windows playback end/repeat: "+audio.State+" "+audio.Position);
                if(stage==0 && Field<MusicTrack?>(page,"currentTrack")?.Key==tracks[0].Key)
                {
                    Check(true,"Real Windows playback completion advances from the last queue item to the first");
                    Check((bool)Call(page,"SetPlaybackMode",MusicPlaybackMode.SingleLoop)!,"Mode selection saves successfully");
                    await (Task)Call(page,"Play",tracks[1])!;stage=1;
                }
                else if(stage==1)
                {
                    double position=audio.Position;
                    if(maxPosition>.45 && position<maxPosition-.25)
                    {
                        Check(Field<MusicTrack>(page,"currentTrack").Key==tracks[1].Key,"Real Windows playback completion restarts the same song in single repeat");
                        await (Task)Call(page,"Skip",1,false)!;
                        Check(Field<MusicTrack>(page,"currentTrack").Key==tracks[2].Key,"Manual next uses the queue despite single repeat");
                        Directory.CreateDirectory(Path.Combine(folder,"music-library.json.tmp"));
                        Check(!(bool)Call(page,"SetPlaybackMode",MusicPlaybackMode.Shuffle)! && Field<ComboBox>(page,"playbackMode").SelectedIndex==2 && Field<MusicLibrary>(page,"library").PlaybackMode==MusicPlaybackMode.SingleLoop,"Save failure restores both mode setting and selector");
                        Directory.Delete(Path.Combine(folder,"music-library.json.tmp"));
                        using var restored=new MusicPage(folder);Check(Field<ComboBox>(restored,"playbackMode").SelectedIndex==2,"Selected playback mode survives page recreation");
                        using(var bmp=new Bitmap(form.Width,form.Height)){form.DrawToBitmap(bmp,new(Point.Empty,form.Size));bmp.Save(Path.Combine(AppContext.BaseDirectory,"music-playback-mode-preview.png"));}
                        stage=2;audio.Stop();form.Close();return;
                    }
                    maxPosition=Math.Max(maxPosition,position);
                }
                timer.Start();
            }
            catch(Exception ex){result=1;log.Add(ex.ToString());form.Close();}
        };
        try{Application.Run(form);return result;}
        finally{page.Dispose();File.WriteAllLines(Path.Combine(AppContext.BaseDirectory,"music-playback-mode-checks.txt"),log);Directory.Delete(folder,true);}
    }
}
