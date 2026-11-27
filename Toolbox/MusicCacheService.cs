using System.Diagnostics;
using System.Text.Json;
namespace OrbitToolbox;
internal sealed class MusicCacheJob
{
    public MusicTrack Track { get; set; } = null!;
    public string State { get; set; } = "等待缓存";
    public string Message { get; set; } = "";
    public long Bytes { get; set; }
    public long Total { get; set; }
    public int Attempts { get; set; }
    public DateTime RetryAt { get; set; }
}
internal sealed class MusicCacheQueue
{
    public bool Paused { get; set; }
    public List<MusicCacheJob> Jobs { get; set; } = [];
}
// UI-thread owner: the independent, permanently muted engine is created only for a queued favorite.
internal sealed class MusicCacheService : IDisposable
{
    readonly MusicLibraryStore library;
    readonly MusicSources sources=new();
    readonly Func<MusicTrack,CancellationToken,Task<PlayResource>> resolve;
    readonly Func<string,string,MusicPlaybackCache> create;
    readonly string stateFile;
    readonly System.Windows.Forms.Timer timer=new(){Interval=1000};
    readonly AudioEngine audio=new();
    readonly CancellationTokenSource stop=new();
    MusicCacheQueue queue=new();
    MusicPlaybackCache? session;
    MusicCacheJob? active;
    CancellationTokenSource? preparing;
    bool busy,disposed;
    int ticks;
    string? savedQueue;
    public string Folder { get; }
    public bool Paused=>queue.Paused;
    public IReadOnlyList<MusicCacheJob> Jobs=>queue.Jobs;
    public MusicCacheService(string folder,Func<MusicTrack,CancellationToken,Task<PlayResource>>? resolver=null,Func<string,string,MusicPlaybackCache>? factory=null)
    {
        resolve=resolver??sources.Resolve;create=factory??((directory,key)=>new MusicPlaybackCache(directory,key));
        Folder=Path.Combine(folder,"music-cache");Directory.CreateDirectory(Folder);stateFile=Path.Combine(Folder,"queue.json");library=new(folder);
        foreach(var path in new[]{stateFile,stateFile+".bak"})try{queue=JsonSerializer.Deserialize<MusicCacheQueue>(File.ReadAllText(path))??new();break;}catch{}
        queue.Jobs=(queue.Jobs??[]).Where(j=>j.Track!=null).DistinctBy(j=>j.Track.Key).ToList();
        foreach(var j in queue.Jobs){if(j.State=="缓存中" || j.State=="准备播放")j.State="等待续传";}
        audio.Volume(0);SyncFavorites();timer.Tick+=async(_,_)=>await Tick();timer.Start();
    }
    public static bool CanCache(PlayResource media)=>media.State=="available" && media.Playable && media.PreviewLimit==null && media.TimelineOffset==0;
    public string? FindCompleted(MusicTrack track)=>MusicPlaybackCache.FindCompleted(Folder,track.Key);
    public void SyncFavorites()
    {
        if(disposed)return;var favorites=library.Load().Favorites;
        if(library.Error!=null)return; // Never erase queue entries after a failed library read.
        var keys=favorites.Select(t=>t.Key).ToHashSet();
        if(active!=null && !keys.Contains(active.Track.Key))StopActive();
        queue.Jobs.RemoveAll(j=>!keys.Contains(j.Track.Key));
        foreach(var t in favorites)
        {
            var j=queue.Jobs.FirstOrDefault(j=>j.Track.Key==t.Key);
            if(j==null){j=new(){Track=t};queue.Jobs.Add(j);}else j.Track=t;
            if(t.Source=="local"){j.State=File.Exists(t.Id)?"本地歌曲":"本地文件已移动";continue;}
            if(FindCompleted(t)!=null)j.State="已完成";
            else if(j.State=="已完成"){j.State="等待缓存";j.RetryAt=default;}
        }
        Save();
    }
    public string? Status(MusicTrack track)
    {
        var j=queue.Jobs.FirstOrDefault(j=>j.Track.Key==track.Key);if(j==null)return null;
        return j.State=="已完成"?"已缓存本地":j.State=="缓存中"?$"静音缓存 {Percent(j)}%":j.State=="本地歌曲"?"本地歌曲":j.State;
    }
    public static int Percent(MusicCacheJob j)=>j.Total>0?(int)Math.Clamp(j.Bytes*100/j.Total,0,100):0;
    public void SetPaused(bool paused){queue.Paused=paused;if(paused)StopActive();Save();}
    public void Retry(){foreach(var j in queue.Jobs.Where(j=>j!=active && j.State!="已完成" && j.Track.Source!="local")){j.RetryAt=default;j.Attempts=0;j.State="等待续传";j.Message="";}Save();}
    public void RetrySource(string source){foreach(var j in queue.Jobs.Where(j=>j!=active && j.State!="已完成" && j.Track.Source==source)){j.RetryAt=default;j.Attempts=0;j.State="等待续传";j.Message="";}Save();}
    async Task Tick()
    {
        if(disposed)return;
        try
        {
            if(++ticks%5==0)SyncFavorites();
            if(active!=null && session!=null)
            {
                active.Bytes=session.Received;active.Total=session.Total;
                if(audio.Error is {} error)Fail(error);
                else if(session.Complete && (audio.Duration>0 || audio.State is 3 or 8)){active.State="已完成";active.Message="本地播放可用";active.Attempts=0;StopActive();Save();}
                else if(DateTime.UtcNow-session.LastProgress>TimeSpan.FromMinutes(2))Fail(session.Error??"播放流暂时无响应，稍后继续");
                else if(ticks%5==0)Save();
            }
            if(busy || active!=null || queue.Paused)return;
            var next=queue.Jobs.FirstOrDefault(j=>j.Track.Source!="local" && j.State!="已完成" && j.RetryAt<=DateTime.UtcNow);if(next==null)return;
            busy=true;active=next;next.State="准备播放";next.Message="正在获取当前播放地址";preparing=CancellationTokenSource.CreateLinkedTokenSource(stop.Token);var ct=preparing.Token;
            try
            {
                var media=await resolve(next.Track,ct);ct.ThrowIfCancellationRequested();
                if(!CanCache(media)){next.State="音源暂不可缓存";next.Message=media.Message+"；仅完整、未加密的可用播放流进入缓存";next.RetryAt=DateTime.UtcNow.AddHours(6);StopActive();Save();return;}
                var cache=create(Folder,next.Track.Key);session=cache;
                await cache.Prepare(media.Url!,ct);ct.ThrowIfCancellationRequested();
                if(cache.Complete){next.State="已完成";next.Bytes=next.Total=cache.Total;StopActive();Save();return;}
                next.State="缓存中";next.Bytes=cache.Received;next.Total=cache.Total;next.Message="独立静音播放 · 接收播放数据";
                audio.Volume(0);audio.Play(cache.Url);Save();
            }
            catch(OperationCanceledException){}catch(Exception ex){if(!disposed && active==next)Fail(ex.Message);}
            finally{busy=false;}
        }
        catch(Exception ex){if(!disposed && active!=null)Fail(ex.Message);}
    }
    void Fail(string message)
    {
        if(active==null)return;active.State="等待重试";active.Message=message;active.Attempts++;active.RetryAt=DateTime.UtcNow.AddSeconds(Math.Min(1800,15*Math.Pow(2,Math.Min(7,active.Attempts))));StopActive();Save();
    }
    void StopActive()
    {
        preparing?.Cancel();preparing?.Dispose();preparing=null;
        // Stop incoming reads first. All acknowledged checkpoints already have flushed audio bytes.
        session?.Dispose();session=null;try{audio.Stop();}catch{}
        if(active!=null && active.State is "缓存中" or "准备播放")active.State="等待续传";active=null;
    }
    void Save()
    {
        try{string text=JsonSerializer.Serialize(queue,new JsonSerializerOptions{WriteIndented=true});if(text==savedQueue)return;string temp=stateFile+".tmp";File.WriteAllText(temp,text);if(File.Exists(stateFile))File.Replace(temp,stateFile,stateFile+".bak");else File.Move(temp,stateFile);savedQueue=text;}catch(Exception ex){if(active!=null)active.Message="进度记录失败："+ex.Message;}
    }
    public void ShowWindow(IWin32Window owner){using var window=new MusicCacheWindow(this);window.ShowDialog(owner);}
    public void Dispose(){if(disposed)return;disposed=true;timer.Stop();stop.Cancel();StopActive();Save();audio.Dispose();sources.Dispose();timer.Dispose();stop.Dispose();}
}
internal sealed class MusicCacheWindow : Form
{
    readonly System.Windows.Forms.Timer timer=new(){Interval=1000};
    public MusicCacheWindow(MusicCacheService cache)
    {
        Text="收藏离线缓存";Size=new(900,560);MinimumSize=new(700,400);StartPosition=FormStartPosition.CenterParent;BackColor=Ui.Bg;ForeColor=Ui.Text;Font=Ui.Font();
        var info=Ui.Label("收藏后自动静音播放并保存数据 · 退出后保留进度 · 下次启动继续 · 完成后优先本地播放",10,Ui.Muted);info.Dock=DockStyle.Top;info.Height=50;info.Padding=new(14,12,14,0);
        var grid=NetSentinel.Theme.Grid();grid.Dock=DockStyle.Fill;foreach(var (n,w) in new[]{("歌曲",190f),("歌手",120f),("进度",100f),("状态",110f),("说明",270f)})NetSentinel.Theme.Column(grid,n,w);
        var buttons=new FlowLayoutPanel{Dock=DockStyle.Bottom,Height=60,Padding=new(12)};
        Button pause=null!;pause=Ui.Button("",()=>{cache.SetPaused(!cache.Paused);RefreshRows();});pause.Width=130;
        buttons.Controls.Add(pause);buttons.Controls.Add(Ui.Button("重试未完成",()=>{cache.Retry();RefreshRows();}));buttons.Controls.Add(Ui.Button("打开缓存目录",()=>Process.Start(new ProcessStartInfo("explorer.exe",cache.Folder){UseShellExecute=true})));
        void RefreshRows(){int top=Math.Max(0,grid.FirstDisplayedScrollingRowIndex);grid.Rows.Clear();foreach(var j in cache.Jobs)grid.Rows.Add(j.Track.Title,j.Track.Artist,j.Total>0?$"{MusicCacheService.Percent(j)}% · {j.Bytes/1048576d:F1} MB":"—",j.State,j.Message);if(top<grid.Rows.Count)grid.FirstDisplayedScrollingRowIndex=top;pause.Text=cache.Paused?"继续自动缓存":"暂停自动缓存";}
        Controls.Add(grid);Controls.Add(info);Controls.Add(buttons);RefreshRows();timer.Tick+=(_,_)=>RefreshRows();timer.Start();
    }
    protected override void Dispose(bool disposing){if(disposing)timer.Dispose();base.Dispose(disposing);}
}
