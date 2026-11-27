using System.Text.Json;

namespace OrbitToolbox;
internal sealed class MusicPlaylist
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "新建歌单";
    public List<MusicTrack> Tracks { get; set; } = [];
}
internal sealed record MusicTrackName(string Title,string OriginalTitle);
internal sealed class MusicLibrary
{
    public MusicPlaybackMode PlaybackMode { get; set; }
    public Dictionary<string,MusicTrackName> TrackNames { get; set; } = [];
    public MusicTrack Named(MusicTrack track)=>TrackNames.TryGetValue(track.Key,out var name)
        ? track with{Title=name.Title,OriginalTitle=name.OriginalTitle}:track;
    public void ApplyTrackNames()
    {
        Favorites=Favorites.Select(Named).ToList();Recent=Recent.Select(Named).ToList();
        Imported=Imported.Select(Named).ToList();LastSearchResults=LastSearchResults.Select(Named).ToList();
        foreach(var playlist in Playlists)playlist.Tracks=playlist.Tracks.Select(Named).ToList();
    }
    public List<MusicTrack> Favorites { get; set; } = [];
    public List<MusicPlaylist> Playlists { get; set; } = [];
    public List<MusicTrack> Recent { get; set; } = [];
    public List<MusicTrack> LastSearchResults { get; set; } = [];
    public string LastSearchQuery { get; set; } = "";
    public string LastSearchMessage { get; set; } = "";
    public int LastSearchSource { get; set; }
    public List<MusicTrack> Imported { get; set; } = [];
}
internal sealed class MusicLibraryStore
{
    readonly string file;
    public string? Error { get; private set; }
    public MusicLibraryStore(string folder) { file = Path.Combine(folder, "music-library.json"); }
    public MusicLibrary Load()
    {
        MusicLibrary? library = null;
        if (File.Exists(file))
        {
            try { library = Read(file); }
            catch (Exception ex)
            {
                Error = "音乐记录读取失败：" + ex.Message;
                try { File.Copy(file, file + ".corrupt-" + DateTime.Now.ToString("yyyyMMddHHmmssfff"), false); } catch { }
                try { library = Read(file + ".bak"); } catch { }
            }
        }
        library ??= new();
        if(!Enum.IsDefined(library.PlaybackMode))library.PlaybackMode=MusicPlaybackMode.ListLoop;
        library.Favorites = Normalize(library.Favorites);
        library.Recent = Normalize(library.Recent).Take(100).ToList();
        library.LastSearchResults = Normalize(library.LastSearchResults);
        library.Imported = Normalize(library.Imported);
        library.Playlists=(library.Playlists??[]).Where(p=>p!=null).ToList();
        var ids=new HashSet<string>();
        foreach(var playlist in library.Playlists)
        {
            if(string.IsNullOrWhiteSpace(playlist.Id) || !ids.Add(playlist.Id)){playlist.Id=Guid.NewGuid().ToString("N");ids.Add(playlist.Id);}
            playlist.Name=string.IsNullOrWhiteSpace(playlist.Name)?"未命名歌单":playlist.Name.Trim();
            playlist.Tracks=Normalize(playlist.Tracks);
        }
        library.LastSearchQuery ??= ""; library.LastSearchMessage ??= "";
        library.LastSearchSource = Math.Clamp(library.LastSearchSource, 0, 4);
        library.TrackNames=(library.TrackNames??[]).Where(p=>p.Value!=null && !string.IsNullOrWhiteSpace(p.Value.Title) && !string.IsNullOrWhiteSpace(p.Value.OriginalTitle)).ToDictionary(p=>p.Key,p=>p.Value);
        library.ApplyTrackNames();
        return library;
    }
    static MusicLibrary Read(string path) => JsonSerializer.Deserialize<MusicLibrary>(File.ReadAllText(path)) ?? throw new JsonException("数据为空");
    static List<MusicTrack> Normalize(List<MusicTrack>? tracks) => (tracks ?? []).Where(t => t != null && !string.IsNullOrWhiteSpace(t.Source) && !string.IsNullOrWhiteSpace(t.Id)).DistinctBy(t => t.Key).ToList();
    public bool Save(MusicLibrary library)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file + ".tmp", JsonSerializer.Serialize(library, new JsonSerializerOptions { WriteIndented = true }));
            if (File.Exists(file)) File.Replace(file + ".tmp", file, file + ".bak"); else File.Move(file + ".tmp", file);
            Error = null; return true;
        }
        catch (Exception ex) { Error = "音乐记录保存失败：" + ex.Message; return false; }
    }
}
