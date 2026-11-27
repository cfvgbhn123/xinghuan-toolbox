using System.Reflection;
using System.Text.Json;

namespace OrbitToolbox;
internal static class MusicRenameChecks
{
    const BindingFlags Private=BindingFlags.Instance|BindingFlags.NonPublic;
    static T Field<T>(MusicPage p,string n)=>(T)typeof(MusicPage).GetField(n,Private)!.GetValue(p)!;
    static object? Call(MusicPage p,string n,params object?[] args)=>typeof(MusicPage).GetMethod(n,Private)!.Invoke(p,args);
    public static int Run()
    {
        string folder=Path.Combine(Path.GetTempPath(),"OrbitRename-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(folder);
        var report=new List<string>();int result=0;
        void Check(bool value,string title){report.Add((value?"PASS ":"FAIL ")+title);if(!value)throw new Exception(title);}
        var track=new MusicTrack("netease","rename","缓存歌曲原名","测试歌手","测试专辑",200,"");
        var pending=track with{Id="pending",Title="尚未缓存"};var other=track with{Source="kugou"};
        var store=new MusicLibraryStore(folder);store.Save(new(){Favorites=[track,pending,other],LastSearchResults=[track],Playlists=[new(){Name="测试歌单",Tracks=[track]}]});
        var cacheFolder=Path.Combine(folder,"music-cache");Directory.CreateDirectory(cacheFolder);string stem=MusicPlaybackCache.Stem(cacheFolder,track.Key);
        File.WriteAllBytes(stem+".mp3",[1,2,3]);File.WriteAllText(stem+".json",JsonSerializer.Serialize(new CacheReceipt{Key=track.Key,Total=3,Prefix=3}));
        using var cache=new MusicCacheService(folder);cache.SetPaused(true);
        using var form=new Form{ClientSize=new(1520,900),Text="星环音乐 · 收藏改名验证",ShowInTaskbar=false};using var page=new MusicPage(folder,false,cache);form.Controls.Add(page);
        form.Shown+=(_,_)=>
        {
            try
            {
                Call(page,"ShowView",MusicView.Favorites,true);var grid=Field<DataGridView>(page,"grid");
                Check(!(bool)Call(page,"RenameTrack",pending,"不可改名")!,"Reject unfinished cache");
                Check(!(bool)Call(page,"RenameTrack",track,"   ")!,"Reject empty name");
                Check((bool)Call(page,"RenameTrack",track,"  我的新歌名  ")!,"Rename a completed cached favorite");
                Check(grid.Rows[0].Cells[2].Value?.ToString()=="我的新歌名" && grid.Rows[0].Cells["Remarks"].Value?.ToString()=="原名：缓存歌曲原名","Favorites show the new title and original-name remark immediately");
                Check(store.Load().Favorites[0].Title=="我的新歌名" && store.Load().Favorites[2].Title==other.Title,"Persist the new name without renaming another provider version");
                Check((bool)Call(page,"RenameTrack",track,"再次改名")! && store.Load().Favorites[0].OriginalTitle==track.Title,"Repeated rename retains the first original title even with stale input");
                Check(cache.FindCompleted(track)==stem+".mp3" && File.ReadAllBytes(stem+".mp3").SequenceEqual(new byte[]{1,2,3}) && cache.Jobs[0].Track.Title=="再次改名","Cache identity, bytes and queue remain consistent");
                var library=Field<MusicLibrary>(page,"library");Call(page,"OpenPlaylist",library.Playlists[0].Id);
                Check(grid.Rows[0].Cells[2].Value?.ToString()=="再次改名","Existing playlist uses the renamed display title");
                Call(page,"CacheSearchResults",new List<MusicTrack>{track},"测试","关键词",0);Call(page,"ShowView",MusicView.Search,true);
                Check(grid.Rows[0].Cells[2].Value?.ToString()=="再次改名","Fresh search metadata does not overwrite the custom display title");
                Directory.CreateDirectory(Path.Combine(folder,"music-library.json.tmp"));
                Check(!(bool)Call(page,"RenameTrack",track,"不应保存")! && library.Named(track).Title=="再次改名" && store.Load().Favorites[0].Title=="再次改名","Save failure rolls back the name and preserves disk state");
                Directory.Delete(Path.Combine(folder,"music-library.json.tmp"));
                Call(page,"ShowView",MusicView.Favorites,true);
                using(var bmp=new Bitmap(form.Width,form.Height)){form.DrawToBitmap(bmp,new(Point.Empty,form.Size));bmp.Save(Path.Combine(AppContext.BaseDirectory,"music-rename-preview.png"));}
                using var restored=new MusicPage(folder,false,cache);Call(restored,"ShowView",MusicView.Favorites,true);
                Check(Field<DataGridView>(restored,"grid").Rows[0].Cells[2].Value?.ToString()=="再次改名" && !restored.EngineCreated && !page.EngineCreated,"Rename and original-name remark survive reopening without activating audio");
            }
            catch(Exception ex){result=1;report.Add(ex.ToString());}
            finally{form.Close();}
        };
        try{Application.Run(form);return result;}
        finally{File.WriteAllLines(Path.Combine(AppContext.BaseDirectory,"music-rename-checks.txt"),report);}
    }
}
