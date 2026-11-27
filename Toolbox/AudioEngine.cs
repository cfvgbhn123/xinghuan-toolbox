using System.Runtime.InteropServices;
namespace OrbitToolbox;

// Foreground playback and the independent muted favorite-cache worker use separate instances.
internal sealed class AudioEngine : IDisposable
{
    dynamic? player;
    bool disposed;
    int requestedVolume=65;
    long completionVersion;
    static readonly Guid EventInterface=new("6BF52A51-394A-11D3-B153-00C04F79FAA6");
    readonly Action<int> stateChanged;
    public AudioEngine(){stateChanged=state=>{if(state==8)Interlocked.Increment(ref completionVersion);};}
    public long CompletionVersion=>Interlocked.Read(ref completionVersion);
    public bool Created => player != null;
    void Ensure()
    {
        if(disposed)throw new ObjectDisposedException(nameof(AudioEngine));
        if(player!=null)return;
        var type=Type.GetTypeFromProgID("WMPlayer.OCX")??throw new IOException("未检测到 Windows 媒体播放组件。");
        player=Activator.CreateInstance(type)??throw new IOException("无法启动系统音频播放组件。");
        // MediaEnded may immediately become Stopped. Retain the event so UI polling cannot miss it.
        ComEventsHelper.Combine((object)player,EventInterface,5101,stateChanged);
        player.settings.autoStart=false;player.settings.volume=requestedVolume;player.settings.mute=requestedVolume==0;
    }
    public void Play(string location)
    {
        if(!MusicSources.SafeMediaUrl(location) && !File.Exists(location))throw new IOException("音频地址无效或本地文件已移动。");
        Ensure();player!.controls.stop();player.error.clearErrorQueue();player.URL=location;player.controls.play();
    }
    public int State { get { try{return player==null?0:(int)player.playState;}catch{return 0;} } }
    public double Position { get {try{return player==null?0:(double)player.controls.currentPosition;}catch{return 0;} } }
    public double Duration { get {try{if(player==null)return 0;dynamic? media=player.currentMedia;return media==null?0:(double)media.duration;}catch{return 0;} } }
    public string? Error { get {if(player==null)return null;try{dynamic p=player;dynamic error=p.error;return (int)error.errorCount>0?(string)error.item(0).errorDescription:null;}catch{return null;} } }
    public void PauseResume(){if(player==null)return;if(State==3)player.controls.pause();else player.controls.play();}
    public void Seek(double seconds){if(player!=null)player.controls.currentPosition=Math.Max(0,seconds);}
    public bool Muted { get {try{if(player==null)return false;dynamic p=player;return (bool)p.settings.mute && (int)p.settings.volume==0;}catch{return false;}} }
    public void Volume(int volume){requestedVolume=Math.Clamp(volume,0,100);if(player!=null){player.settings.volume=requestedVolume;player.settings.mute=requestedVolume==0;}}
    public void Stop(){if(player!=null)player.controls.stop();}
    public void Dispose(){if(disposed)return;disposed=true;if(player==null)return;try{player.controls.stop();player.close();}finally{try{ComEventsHelper.Remove((object)player,EventInterface,5101,stateChanged);}finally{Marshal.FinalReleaseComObject(player);player=null;}}}
}
