using System.Reflection;

namespace OrbitToolbox;
internal static class MusicPlaylistChecks
{
    const BindingFlags Private=BindingFlags.Instance|BindingFlags.NonPublic;
    static T Field<T>(MusicPage page,string name)=>(T)typeof(MusicPage).GetField(name,Private)!.GetValue(page)!;
    static object? Call(MusicPage page,string name,params object?[] args)=>typeof(MusicPage).GetMethod(name,Private)!.Invoke(page,args);
    public static int Run()
    {
        string folder=Path.Combine(Path.GetTempPath(),"OrbitPlaylists-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(folder);
        var report=new List<string>();int result=0;
        void Check(bool valid,string title){report.Add((valid?"PASS ":"FAIL ")+title);if(!valid)throw new Exception(title);}
        var tracks=Enumerable.Range(0,40).Select(i=>new MusicTrack("local","song-"+i,"歌曲 "+i,"测试歌手","测试专辑",200,"")).ToList();
        var store=new MusicLibraryStore(folder);store.Save(new(){Favorites=[tracks[0]],LastSearchResults=tracks,LastSearchQuery="测试"});
        using var form=new Form{ClientSize=new(1720,900),Text="星环音乐 · 歌单验证",ShowInTaskbar=false};using var page=new MusicPage(folder);form.Controls.Add(page);
        form.Shown+=(_,_)=>
        {
            try
            {
                var grid=Field<DataGridView>(page,"grid");var picker=Field<ComboBox>(page,"playlistPicker");
                Check(picker.Items.Count==1 && picker.Items[0]!.ToString()!.Contains("我的收藏 · 默认 (1)"),"Existing favorites appear as the default playlist without migration or duplication");
                Check((bool)Call(page,"CreatePlaylist","通勤",null)!,"Create a named playlist");
                var library=Field<MusicLibrary>(page,"library");string commute=library.Playlists.Single().Id;
                Check(Field<MusicView>(page,"currentView")==MusicView.Playlist && grid.Rows.Count==0,"New empty playlist opens immediately");
                Check(!(bool)Call(page,"CreatePlaylist","  通勤  ",null)! && !(bool)Call(page,"CreatePlaylist","我的收藏",null)! && !(bool)Call(page,"CreatePlaylist"," ",null)!,"Reject duplicate, reserved and empty playlist names");
                foreach(var track in tracks.Take(30))Call(page,"AddPlaylistTrack",commute,track);
                Call(page,"AddPlaylistTrack",commute,tracks[0]);
                Check(grid.Rows.Count==30 && store.Load().Playlists.Single().Tracks.Count==30,"Add songs persists metadata and does not duplicate an existing source version");
                grid.CurrentCell=grid.Rows[14].Cells[2];grid.FirstDisplayedScrollingRowIndex=7;int top=grid.FirstDisplayedScrollingRowIndex;
                Call(page,"CreatePlaylist","休息",tracks[35]);string relax=library.Playlists.Last().Id;
                Call(page,"OpenPlaylist",commute);
                Check(((MusicTrack)grid.CurrentRow!.Tag!).Key==tracks[14].Key && grid.FirstDisplayedScrollingRowIndex==top,"Each custom playlist retains selection and scroll when switching");
                Check((bool)Call(page,"RenamePlaylist",commute,"每日通勤")! && store.Load().Playlists.First().Name=="每日通勤","Renaming preserves playlist identity and songs on disk");
                Check((bool)Call(page,"RemovePlaylistTrack",tracks[0])! && library.Favorites.Any(t=>t.Key==tracks[0].Key),"Removing a song from a custom playlist preserves the default favorites playlist");
                Call(page,"AddPlaylistTrack","",tracks[1]);Call(page,"AddPlaylistTrack","",tracks[1]);
                Check(store.Load().Favorites.Count==2,"Adding to the default playlist updates the same favorites list and deduplicates");
                Call(page,"OpenPlaylist","");Check(grid.Rows.Count==2&&!Field<Button>(page,"deletePlaylistButton").Enabled&&!Field<Button>(page,"renamePlaylistButton").Enabled,"Default playlist can be opened and cannot be deleted or renamed");
                Check(!(bool)Call(page,"DeletePlaylist","")!,"Default playlist is also protected in the mutation layer");
                Call(page,"OpenPlaylist",commute);int count=library.Playlists.First().Tracks.Count;
                Directory.CreateDirectory(Path.Combine(folder,"music-library.json.tmp"));
                Check(!(bool)Call(page,"CreatePlaylist","不会保存",null)! && library.Playlists.Count==2,"Failed playlist creation rolls back");
                Check(!(bool)Call(page,"RenamePlaylist",commute,"不会改名")! && library.Playlists.First().Name=="每日通勤","Failed rename rolls back");
                Check(!(bool)Call(page,"AddPlaylistTrack",commute,tracks[39])! && library.Playlists.First().Tracks.Count==count,"Failed song addition rolls back");
                Check(!(bool)Call(page,"RemovePlaylistTrack",tracks[1])! && library.Playlists.First().Tracks.Count==count,"Failed song removal rolls back");
                Check(!(bool)Call(page,"DeletePlaylist",commute)! && library.Playlists.Count==2,"Failed deletion restores the playlist and its position");
                Directory.Delete(Path.Combine(folder,"music-library.json.tmp"));
                Call(page,"ShowView",MusicView.Search,true);grid.CurrentCell=grid.Rows[22].Cells[2];
                Call(page,"OpenPlaylist",relax);Call(page,"ShowView",MusicView.Search,true);
                Check(grid.Rows.Count==40 && ((MusicTrack)grid.CurrentRow!.Tag!).Key==tracks[22].Key,"Search results and selection survive custom playlist browsing");
                typeof(ContextMenuStrip).GetMethod("OnOpening",Private)!.Invoke(grid.ContextMenuStrip,[new System.ComponentModel.CancelEventArgs()]);
                var targets=(ToolStripMenuItem)grid.ContextMenuStrip!.Items[4];((ToolStripMenuItem)targets.DropDownItems[2]).PerformClick();
                Check(store.Load().Playlists.Single(p=>p.Id==relax).Tracks.Any(t=>t.Key==tracks[22].Key),"Song context menu adds the exact selected result to the chosen custom playlist");
                Call(page,"OpenPlaylist",relax);Call(page,"RemovePlaylistTrack",tracks[22]);
                Call(page,"OpenPlaylist",commute);
                using(var bmp=new Bitmap(form.Width,form.Height)){form.DrawToBitmap(bmp,new(Point.Empty,form.Size));bmp.Save(Path.Combine(AppContext.BaseDirectory,"music-playlists-preview.png"));}
                Check((bool)Call(page,"DeletePlaylist",commute)! && Field<MusicView>(page,"currentView")==MusicView.Favorites && library.Playlists.Single().Id==relax,"Deleting the active custom playlist returns to favorites and keeps other playlists");
                using var restored=new MusicPage(folder);var reloaded=Field<MusicLibrary>(restored,"library");
                Check(reloaded.Playlists.Single().Tracks.Single().Key==tracks[35].Key && reloaded.Favorites.Count==2,"Custom playlists and original favorites restore after page recreation");
                Check(!page.EngineCreated && !restored.EngineCreated,"Playlist management performs no playback or audio activation");
            }
            catch(Exception ex){result=1;report.Add(ex.ToString());}
            finally{form.Close();}
        };
        try{Application.Run(form);return result;}
        finally{File.WriteAllLines(Path.Combine(AppContext.BaseDirectory,"music-playlist-checks.txt"),report);Directory.Delete(folder,true);}
    }
}
