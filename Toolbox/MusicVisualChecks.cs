using System.Reflection;

namespace OrbitToolbox;
internal static class MusicVisualChecks
{
    const BindingFlags Private=BindingFlags.Instance|BindingFlags.NonPublic;
    static T Field<T>(object target,string name)=>(T)target.GetType().GetField(name,Private)!.GetValue(target)!;
    static IEnumerable<Control> Descendants(Control parent)=>parent.Controls.Cast<Control>().SelectMany(c=>new[]{c}.Concat(Descendants(c)));
    public static int Run()
    {
        string folder=Path.Combine(Path.GetTempPath(),"OrbitVisual-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(folder);
        string wav=Path.Combine(folder,"tone.wav");
        using(var writer=new BinaryWriter(File.Create(wav)))
        {
            int rate=48000,bytes=rate*12*2;writer.Write("RIFF"u8);writer.Write(36+bytes);writer.Write("WAVEfmt "u8);writer.Write(16);writer.Write((short)1);writer.Write((short)1);writer.Write(rate);writer.Write(rate*2);writer.Write((short)2);writer.Write((short)16);writer.Write("data"u8);writer.Write(bytes);
            for(int i=0;i<rate*12;i++)writer.Write((short)(Math.Sin(2*Math.PI*440*i/rate)*16000));
        }
        var report=new List<string>();int result=0;
        void Check(bool valid,string title){report.Add((valid?"PASS ":"FAIL ")+title);if(!valid)throw new Exception(title);}
        var silence=MusicSpectrum.Analyze(new float[2048],48000);Check(silence.All(v=>v==0),"Silent PCM produces no invented spectrum");
        var tone=MusicSpectrum.Analyze(Enumerable.Range(0,2048).Select(i=>(float)(Math.Sin(2*Math.PI*440*i/48000)*.5)).ToArray(),48000);
        int strongest=Array.IndexOf(tone,tone.Max());Check(strongest>=11&&strongest<=14&&tone.Max()>.8,"FFT places a 440 Hz tone in its measured frequency band");
        using var form=new Form{ClientSize=new(1720,900),Text="星环音乐 · 频谱验证",ShowInTaskbar=false};using var page=new MusicPage(folder,true);
        using var timer=new System.Windows.Forms.Timer{Interval=300};int ticks=0,stage=0;float previous=0;
        var audio=Field<AudioEngine>(page,"audio");audio.Volume(5);
        var visual=Descendants(page).OfType<MusicVisualizer>().Single();
        void Snapshot(string name){using var bmp=new Bitmap(form.Width,form.Height);form.DrawToBitmap(bmp,new(Point.Empty,form.Size));bmp.Save(Path.Combine(AppContext.BaseDirectory,name));}
        form.Shown+=async(_,_)=>
        {
            try
            {
                // Real navigation adds the music page after the shell is already visible.
                form.Controls.Add(page);
                Check(!page.EngineCreated,"Opening instruments does not start playback");
                Check(visual.Left>800 && visual.Width>400,"Wide layout places instruments at the upper right");
                await (Task)typeof(MusicPage).GetMethod("Play",Private)!.Invoke(page,[new MusicTrack("local",wav,"440 Hz · 本地验证","测试音频","",12,"")])!;
                timer.Start();
            }
            catch(Exception ex){result=1;report.Add(ex.ToString());form.Close();}
        };
        timer.Tick+=(_,_)=>
        {
            try
            {
                if(++ticks>40)throw new Exception("Timed out: "+Field<MusicSpectrum>(visual,"spectrum").Error);
                if(stage==0 && audio.State==3 && Field<float[]>(visual,"levels").Max()>.05)
                {
                    Check(Field<MusicSpectrum>(visual,"spectrum").Error==null,"WASAPI loopback measures real speaker output");
                    Snapshot("music-visual-playing.png");previous=Field<float>(visual,"angle");stage=1;
                }
                else if(stage==1)
                {
                    Check(Field<float>(visual,"angle")!=previous,"Record rotates during playback");audio.PauseResume();stage=2;
                }
                else if(stage==2 && audio.State==2){previous=Field<float>(visual,"angle");stage=3;}
                else if(stage==3)
                {
                    Check(previous==Field<float>(visual,"angle"),"Pause freezes the record angle");Check(Field<float[]>(visual,"values").All(v=>v==0),"Pause clears live spectrum input");
                    form.ClientSize=new(1100,900);stage=4;
                }
                else if(stage==4)
                {
                    Check(visual.Width>900,"Narrow layout keeps the instruments visible above search controls");
                    Check(visual.Parent!.Controls.OfType<FlowLayoutPanel>().All(p=>!p.Visible || p.Bottom<=visual.Top || p.Top>=visual.Bottom),"Instruments do not overlap search or tab controls");
                    Snapshot("music-visual-narrow.png");audio.PauseResume();stage=5;
                }
                else if(stage==5 && audio.State==3 && Field<float[]>(visual,"values").Max()>.05)
                {
                    Check(true,"Resume restarts real spectrum capture");form.ClientSize=new(1720,900);stage=6;
                }
                else if(stage==6)
                {
                    Check(visual.Left>800,"Resizing back restores the upper-right layout");
                    page.Hide();form.Controls.Remove(page);previous=Field<float>(visual,"angle");stage=7;
                }
                else if(stage==7)
                {
                    Check(!Field<System.Windows.Forms.Timer>(visual,"animation").Enabled && !Field<bool>(visual,"capturing"),$"Leaving music stops animation and capture while audio continues (visible={visual.Visible}, timer={Field<System.Windows.Forms.Timer>(visual,"animation").Enabled}, capture={Field<bool>(visual,"capturing")})");
                    Check(audio.State==3,"Navigating away keeps music playing");form.Controls.Add(page);page.Show();stage=8;
                }
                else if(stage==8 && Field<float[]>(visual,"values").Max()>.05)
                {
                    Check(Field<float>(visual,"angle")!=previous,"Returning to the retained music page resumes animation and capture");audio.Stop();timer.Stop();form.Close();
                }
            }
            catch(Exception ex){result=1;report.Add(ex.ToString());timer.Stop();form.Close();}
        };
        try{Application.Run(form);return result;}
        finally{page.Dispose();File.WriteAllLines(Path.Combine(AppContext.BaseDirectory,"music-visual-checks.txt"),report);Directory.Delete(folder,true);}
    }
}
