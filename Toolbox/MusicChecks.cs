using System.Text.Json;
namespace OrbitToolbox;
internal static class MusicChecks
{
    static void Check(bool valid,string message,List<string> log){log.Add((valid?"PASS ":"FAIL ")+message);if(!valid)throw new Exception(message);}
    public static int Unit()
    {
        var log=new List<string>();
        try
        {
            Check(MusicSources.SafeMediaUrl("https://audio.example/a.mp3")&&!MusicSources.SafeMediaUrl("javascript:alert(1)")&&!MusicSources.SafeMediaUrl("https://u:p@example.com/a"),"Only HTTP media without embedded credentials",log);
            var local=new MusicTrack("netease","1","Title","Artist","Album",210,"https://music.163.com/song?id=1");var other=local with{Source="kugou"};Check(local.Key!=other.Key,"IDs stay scoped to their source",log);
            var result=MusicSources.ParseSearch("netease","""{"code":200,"result":{"songs":[{"id":123,"name":"Song","artists":[{"name":"Singer"}],"album":{"name":"Album"},"duration":200000}]}}""");
            Check(result.Count==1&&result[0].Duration==200&&result[0].Artist=="Singer","Netease metadata normalization",log);
            var paid=MusicSources.ParsePlayback("netease","""{"data":[{"id":123,"code":404,"url":null}]}""");Check(!paid.Playable,"Missing stream never treated as playable",log);
            var preview=MusicSources.ParsePlayback("netease","""{"data":[{"code":200,"url":"https://example.com/sample.mp3","freeTrialInfo":{"start":30,"end":60},"time":210000}]}""");Check(preview.State=="preview"&&preview.PreviewLimit==30,"Platform trial interval retained",log);
            var badTrial=MusicSources.ParsePlayback("netease","""{"data":[{"code":200,"url":"https://example.com/sample.mp3","freeTrialInfo":{}}]}""");Check(!badTrial.Playable,"Unknown trial duration never treated as full playback",log);
            var freeKg=MusicSources.ParsePlayback("kugou","""{"status":1,"url":"https://example.com/free.mp3","pay_type":0,"privilege":8,"timeLength":190}""");Check(freeKg.Playable,"Privilege value 8 alone does not incorrectly block a free track",log);
            var kg=MusicSources.ParsePlayback("kugou","""{"status":1,"url":"https://example.com/paid.mp3","pay_type":3,"privilege":10} """);Check(!kg.Playable,"Payment-restricted response sent to official player",log);
            Check(MusicSources.QishuiId("https://www.qishui.com/share/track?track_id=7541637397965064207")=="7541637397965064207","Official Qishui track import",log);
            bool bad=false;try{MusicSources.QishuiId("https://evil.example/share/track?track_id=7541637397965064207");}catch(IOException){bad=true;}Check(bad,"Reject third-party share hosts",log);
            var qs=MusicSources.ParseQishui("123456","""{"audioWithLyricsOption":{"trackName":"Demo","artistName":"Demo","duration":214.419,"offsetStart":143.04,"offsetDuration":60.001,"url":"https://example.com/sample.m4a","encrypt":false,"hasCopyright":true,"status_code":0,"group_playable_level":"pay","lyrics":{"sentences":[{"startMs":143040,"text":"demo"}]}}}""");
            Check(qs.Resource.State=="preview"&&qs.Resource.TimelineOffset==143.04&&qs.Resource.PreviewLimit==60.001,"Qishui clip length and lyric timeline remain separate",log);
            var encrypted=MusicSources.ParseQishui("123456","""{"audioWithLyricsOption":{"trackName":"Demo","encrypt":true,"url":"https://example.com/encrypted.m4a"}}""");Check(!encrypted.Resource.Playable,"Encrypted audio delegated to official player",log);
            var lrc=MusicSources.ParseLrc("[00:01.25][00:03.50]demo\n[ar:metadata]");Check(lrc.Count==2&&lrc[0].Seconds==1.25&&lrc[1].Seconds==3.5,"LRC multiple timestamps parsed",log);
            using var engine=new AudioEngine();Check(!engine.Created,"Audio engine creation is lazy",log);
            return 0;
        }
        catch(Exception ex){log.Add(ex.ToString());return 1;}
        finally{File.WriteAllLines(Path.Combine(AppContext.BaseDirectory,"music-checks.txt"),log);}
    }
    public static async Task<int> Network()
    {
        var log=new List<object>();bool valid=true;using var sources=new MusicSources();
        using var cts=new CancellationTokenSource(TimeSpan.FromSeconds(70));
        try
        {
            foreach(string source in new[]{"netease","kugou","kuwo","migu"})
            {
                var r=await sources.Search(source,"晴天",cts.Token);log.Add(new{Source=source,Success=r.Success,Count=r.Tracks.Count,Message=r.Message,Sample=r.Tracks.FirstOrDefault()});valid&=r.Success&&r.Tracks.Count>0;
            }
            foreach(var track in new[]{new MusicTrack("netease","2668397359","公开测试样本","","",0,""),new MusicTrack("kugou","326D82A8864A9CD24E9408307E3ACA0F","免费测试样本","","",190,"")})
            {
                var p=await sources.Resolve(track,cts.Token);log.Add(new{Source=track.Source,Id=track.Id,p.State,p.Message,HasUrl=p.Url!=null,p.Duration,p.PreviewLimit});valid&=p.Playable;
            }
            var qs=await sources.ImportQishui("https://www.qishui.com/share/track?track_id=7541637397965064207",cts.Token);log.Add(new{Source="qishui",qs.Track.Title,qs.Resource.State,qs.Resource.Duration,qs.Resource.TimelineOffset,qs.Resource.PreviewLimit,Lyrics=qs.Resource.Lyrics?.Count});valid&=qs.Resource.State=="preview"&&qs.Resource.Playable;
            return valid?0:1;
        }
        catch(Exception ex){log.Add(new{Error=ex.Message});return 1;}
        finally{File.WriteAllText(Path.Combine(AppContext.BaseDirectory,"music-network-checks.json"),JsonSerializer.Serialize(log,new JsonSerializerOptions{WriteIndented=true}));}
    }
    public static int UiSmoke()
    {
        string folder=Path.Combine(Path.GetTempPath(),"OrbitMusicUi-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(folder);
        using var form=new Form{Text="星环音乐 · 界面验证",ClientSize=new(1420,850),StartPosition=FormStartPosition.CenterScreen,BackColor=Ui.Bg};using var page=new MusicPage(folder,true);form.Controls.Add(page);int result=0;
        using var timer=new System.Windows.Forms.Timer{Interval=1400};timer.Tick+=(_,_)=>{timer.Stop();try{using var bmp=new Bitmap(form.Width,form.Height);form.DrawToBitmap(bmp,new Rectangle(Point.Empty,form.Size));bmp.Save(Path.Combine(AppContext.BaseDirectory,"music-preview.png"));if(page.EngineCreated)throw new Exception("Opening music page activated audio engine");File.WriteAllText(Path.Combine(AppContext.BaseDirectory,"music-ui-checks.txt"),"PASS music page opens without network calls or an audio engine\n");}catch(Exception ex){result=1;File.WriteAllText(Path.Combine(AppContext.BaseDirectory,"music-ui-checks.txt"),ex.ToString());}form.Close();};form.Shown+=(_,_)=>timer.Start();Application.Run(form);Directory.Delete(folder,true);return result;
    }
    public static int AudioSmoke()
    {
        string file=Path.Combine(Path.GetTempPath(),"OrbitAudio-"+Guid.NewGuid().ToString("N")+".wav");
        using(var w=new BinaryWriter(File.Create(file))){int bytes=5*22050*2;w.Write(System.Text.Encoding.ASCII.GetBytes("RIFF"));w.Write(36+bytes);w.Write(System.Text.Encoding.ASCII.GetBytes("WAVEfmt "));w.Write(16);w.Write((short)1);w.Write((short)1);w.Write(22050);w.Write(44100);w.Write((short)2);w.Write((short)16);w.Write(System.Text.Encoding.ASCII.GetBytes("data"));w.Write(bytes);w.Write(new byte[bytes]);}
        var log=new List<string>();using var form=new Form{ShowInTaskbar=false,Opacity=0,Size=new(1,1)};using var audio=new AudioEngine();using var timer=new System.Windows.Forms.Timer{Interval=500};int count=0,result=0;
        form.Shown+=(_,_)=>{audio.Volume(0);audio.Play(file);timer.Start();};timer.Tick+=(_,_)=>{count++;try{if(count==3){Check(audio.Created&&audio.State==3,"Windows media engine decodes a generated silent WAV",log);audio.Seek(2);audio.PauseResume();}if(count==4){Check(audio.State==2,"Pause changes playback state",log);audio.PauseResume();}if(count>=5){Check(audio.Position>=2,"Seeking and resume work",log);audio.Stop();timer.Stop();form.Close();}}catch(Exception ex){result=1;log.Add(ex.ToString());timer.Stop();form.Close();}};
        try{Application.Run(form);return result;}finally{audio.Dispose();File.Delete(file);File.WriteAllLines(Path.Combine(AppContext.BaseDirectory,"music-audio-checks.txt"),log);}
    }

    public static int StreamSmoke()
    {
        var log=new List<string>();using var sources=new MusicSources();using var cts=new CancellationTokenSource(TimeSpan.FromSeconds(20));
        PlayResource media;
        try{media=sources.Resolve(new MusicTrack("netease","2668397359","公开测试样本","","",0,""),cts.Token).GetAwaiter().GetResult();if(!media.Playable)throw new IOException(media.Message);}
        catch(Exception ex){File.WriteAllText(Path.Combine(AppContext.BaseDirectory,"music-stream-checks.txt"),"FAIL "+ex.Message);return 1;}
        using var form=new Form{ShowInTaskbar=false,Opacity=0,Size=new(1,1)};using var audio=new AudioEngine();using var timer=new System.Windows.Forms.Timer{Interval=500};int ticks=0,result=0;
        form.Shown+=(_,_)=>{audio.Volume(0);audio.Play(media.Url!);timer.Start();};
        timer.Tick+=(_,_)=>{ticks++;try{if(audio.State==3 && audio.Position>0.5){log.Add("PASS current public MP3 stream decoded by Windows media engine (muted)");log.Add("Observed duration: "+audio.Duration.ToString("0.###"));audio.Stop();timer.Stop();form.Close();}else if(ticks>30 || audio.Error!=null)throw new IOException(audio.Error??"Timed out starting stream");}catch(Exception ex){result=1;log.Add("FAIL "+ex.Message);audio.Stop();timer.Stop();form.Close();}};
        try{Application.Run(form);return result;}finally{File.WriteAllLines(Path.Combine(AppContext.BaseDirectory,"music-stream-checks.txt"),log);}
    }
}
