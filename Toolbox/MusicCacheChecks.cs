using System.Net;
using System.Net.Http.Headers;
using System.Text;
namespace OrbitToolbox;
internal static class MusicCacheChecks
{
    sealed class Origin : HttpMessageHandler
    {
        public byte[] Data=Enumerable.Range(0,420000).Select(i=>(byte)(i*17)).ToArray();
        public bool Ranges=true;
        public string Mime="audio/mpeg",Tag="v1";
        public List<long> Starts=[];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken cancellationToken)
        {
            long from=0,to=Data.Length-1;
            if(Ranges && request.Headers.Range?.Ranges.FirstOrDefault() is {} range){from=range.From??0;to=Math.Min(range.To??to,to);}
            Starts.Add(from);var response=new HttpResponseMessage(Ranges?HttpStatusCode.PartialContent:HttpStatusCode.OK){Content=new ByteArrayContent(Data[(int)from..((int)to+1)])};
            response.Content.Headers.ContentType=new(Mime);response.Headers.ETag=new("\""+Tag+"\"");
            if(Ranges)response.Content.Headers.ContentRange=new ContentRangeHeaderValue(from,to,Data.Length);
            return Task.FromResult(response);
        }
    }
    static readonly List<string> results=[];
    static void Check(bool value,string name){if(!value)throw new Exception(name);results.Add("PASS "+name);}
    public static int Run()
    {
        int code=0;using var form=new Form{ShowInTaskbar=false,WindowState=FormWindowState.Minimized};
        form.Shown+=async(_,_)=>{try{await RunAsync();}catch(Exception ex){results.Add("FAIL "+ex);code=1;}finally{File.WriteAllLines(Path.Combine(AppContext.BaseDirectory,"music-cache-checks.txt"),results);form.Close();}};
        Application.Run(form);return code;
    }
    static async Task RunAsync()
    {
        string folder=Path.Combine(Path.GetTempPath(),"OrbitCacheChecks-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(folder);
        using var client=new HttpClient(new SocketsHttpHandler{UseProxy=false}){Timeout=TimeSpan.FromSeconds(10)};
        async Task<byte[]> Read(string url,long? from=null,long? to=null)
        {using var request=new HttpRequestMessage(HttpMethod.Get,url);if(from!=null)request.Headers.Range=new(from,to);using var response=await client.SendAsync(request);response.EnsureSuccessStatusCode();return await response.Content.ReadAsByteArrayAsync();}
        try
        {
            Check(MusicPlaybackCache.ParseRange("bytes=-20",100,out long s,out long e)&&s==80&&e==99,"HTTP suffix ranges");
            Check(!MusicPlaybackCache.ParseRange("bytes=100-",100,out _,out _)&&!MusicPlaybackCache.ParseRange("bytes=0-1,3-4",100,out _,out _),"invalid ranges rejected");
            var origin=new Origin();
            using(var cache=new MusicPlaybackCache(folder,"resume",origin))
            {
                await cache.Prepare("https://unit.test/audio",default);var partial=await Read(cache.Url,0,99999);
                Check(partial.SequenceEqual(origin.Data[..100000])&&cache.Received==100000&&!cache.Complete,"interrupted prefix durable and incomplete");
                Check(MusicPlaybackCache.FindCompleted(folder,"resume")==null,"partial file never used as complete audio");
                using var head=await client.SendAsync(new(HttpMethod.Head,cache.Url));Check(head.Content.Headers.ContentLength==origin.Data.Length&&cache.Received==100000,"HEAD does not consume or save audio");
                using var bad=await client.GetAsync(cache.Url.Replace("/audio.mp3","/other.mp3"));Check(bad.StatusCode==HttpStatusCode.NotFound,"relay requires private exact path");
            }
            origin=new Origin();
            using(var cache=new MusicPlaybackCache(folder,"resume",origin))
            {
                Check(cache.Received==100000,"restart restores checkpoint");await cache.Prepare("https://unit.test/refreshed-url",default);var all=await Read(cache.Url);
                // The sender checkpoints after delivering the final chunk; allow that worker to finish.
                for(int i=0;i<40&&!cache.Complete;i++)await Task.Delay(25);
                Check(all.SequenceEqual(origin.Data)&&cache.Complete,"resumed stream has no missing or repeated bytes");
                Check(origin.Starts.Contains(100000),"new playback URL resumes at stored byte offset");
                Check(File.ReadAllBytes(cache.FinalPath).SequenceEqual(origin.Data),"completed local file equals original bytes");
                Check(MusicPlaybackCache.FindCompleted(folder,"resume")==cache.FinalPath,"completed audio discoverable without network");
            }
            async Task Prefix(string key){using var cache=new MusicPlaybackCache(folder,key,new Origin());await cache.Prepare("https://unit.test/audio",default);await Read(cache.Url,0,99999);for(int i=0;i<40&&cache.Received<100000;i++)await Task.Delay(25);}
            await Prefix("changed");origin=new Origin();origin.Data[0]^=1;
            using(var cache=new MusicPlaybackCache(folder,"changed",origin)){await cache.Prepare("https://unit.test/audio",default);Check(cache.Received==0,"changed content resets old partial bytes");}
            await Prefix("etag");origin=new Origin{Tag="v2"};
            using(var cache=new MusicPlaybackCache(folder,"etag",origin)){await cache.Prepare("https://unit.test/audio",default);Check(cache.Received==0,"changed validator resets old partial bytes");}
            await Prefix("ignored");origin=new Origin{Ranges=false};
            using(var cache=new MusicPlaybackCache(folder,"ignored",origin)){await cache.Prepare("https://unit.test/audio",default);Check(cache.Received==0,"server ignoring Range restarts safely");var all=await Read(cache.Url);for(int i=0;i<40&&!cache.Complete;i++)await Task.Delay(25);Check(all.SequenceEqual(origin.Data)&&cache.Complete,"non-range playback preserves original data");}
            Check(!MusicCacheService.CanCache(new("https://unit.test/audio","preview","preview",200,0,60)),"preview excluded from full-song cache");
            Check(!MusicCacheService.CanCache(new(null,"website","unavailable")),"unavailable media excluded");
            using(var cache=new MusicPlaybackCache(folder,"empty",new Origin())){Check(!cache.Complete&&cache.Received==0,"new job begins incomplete");}
            // Actual installed media engine, with synthesized local test audio (no network music).
            byte[] wav=new byte[44+44100*2*4];using(var ms=new MemoryStream(wav))using(var w=new BinaryWriter(ms)){w.Write(Encoding.ASCII.GetBytes("RIFF"));w.Write(wav.Length-8);w.Write(Encoding.ASCII.GetBytes("WAVEfmt "));w.Write(16);w.Write((short)1);w.Write((short)1);w.Write(44100);w.Write(88200);w.Write((short)2);w.Write((short)16);w.Write(Encoding.ASCII.GetBytes("data"));w.Write(wav.Length-44);}
            using(var cache=new MusicPlaybackCache(folder,"wmp",new Origin{Data=wav,Mime="audio/wav"}))using(var engine=new AudioEngine())
            {
                await cache.Prepare("https://unit.test/audio.wav",default);engine.Volume(0);engine.Play(cache.Url);
                bool playing=false;for(int i=0;i<160&&!cache.Complete;i++){playing|=engine.State==3;await Task.Delay(100);}
                Check(cache.Complete,"real muted Windows player consumes relay and completes cache");
                Check(engine.Muted,"background engine remains muted");
                Check(File.ReadAllBytes(cache.FinalPath).SequenceEqual(wav),"real player cache is lossless original stream");engine.Stop();
            }
            var track=new MusicTrack("test","favorite","Synthetic audio","Test","",4,"https://unit.test/");
            string queueFolder=Path.Combine(folder,"queue-test");var library=new MusicLibraryStore(queueFolder);library.Save(new(){Favorites=[track]});
            Func<MusicTrack,CancellationToken,Task<PlayResource>> resolver=(_,_)=>Task.FromResult(new PlayResource("https://unit.test/audio.wav","available","test"));
            Func<string,string,MusicPlaybackCache> factory=(directory,key)=>new(directory,key,new Origin{Data=wav,Mime="audio/wav"});
            using(var worker=new MusicCacheService(queueFolder,resolver,factory)){worker.SetPaused(true);Check(worker.Jobs.Count==1,"startup discovers existing favorites");}
            using(var worker=new MusicCacheService(queueFolder,resolver,factory))
            {
                Check(worker.Paused&&worker.Jobs.Count==1,"pause and queue persist across restart");worker.SetPaused(false);
                for(int i=0;i<200&&worker.FindCompleted(track)==null;i++)await Task.Delay(100);
                Check(worker.FindCompleted(track)!=null,"startup queue completes favorite without opening music page");
                library.Save(new());worker.SyncFavorites();Check(worker.Jobs.Count==0,"removing favorite removes background job");
                Check(worker.FindCompleted(track)!=null,"removing favorite preserves completed local audio");
            }
        }
        finally{try{Directory.Delete(folder,true);}catch{}}
    }
}
