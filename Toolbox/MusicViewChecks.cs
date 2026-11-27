using System.Reflection;

namespace OrbitToolbox;
internal static class MusicViewChecks
{
    static readonly BindingFlags Private=BindingFlags.Instance|BindingFlags.NonPublic;
    static T Field<T>(MusicPage page,string name)=>(T)typeof(MusicPage).GetField(name,Private)!.GetValue(page)!;
    static object? Call(MusicPage page,string method,params object?[] args)=>typeof(MusicPage).GetMethod(method,Private)!.Invoke(page,args);
    static void ClickHeart(DataGridView grid,int row)=>typeof(DataGridView).GetMethod("OnCellContentClick",Private)!.Invoke(grid,[new DataGridViewCellEventArgs(0,row)]);
    public static int Run()
    {
        string folder=Path.Combine(Path.GetTempPath(),"OrbitMusicViews-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(folder);
        var report=new List<string>();int result=0;
        void Check(bool success,string title){report.Add((success?"PASS ":"FAIL ")+title);if(!success)throw new Exception(title);}
        var tracks=Enumerable.Range(0,40).Select(i=>new MusicTrack("netease",i.ToString(),"歌曲 "+i,"测试歌手","测试专辑",200,"https://music.163.com/song?id="+i)).ToList();
        var store=new MusicLibraryStore(folder);
        Check(store.Save(new MusicLibrary{Favorites=[tracks[0]],Recent=[tracks[2]],LastSearchResults=tracks,LastSearchQuery="测试搜索",LastSearchMessage="已缓存40首"}),"Seed isolated library");
        using var form=new Form{Text="音乐标签回归验证",ClientSize=new(1300,820),ShowInTaskbar=false,Opacity=0};using var page=new MusicPage(folder);form.Controls.Add(page);
        using var timer=new System.Windows.Forms.Timer{Interval=350};
        timer.Tick+=(_,_)=>
        {
            timer.Stop();
            try
            {
                var grid=Field<DataGridView>(page,"grid");
                Check(grid.Rows.Count==40&&!page.EngineCreated,"Cached search restores without network or playback");
                grid.CurrentCell=grid.Rows[11].Cells[2];ClickHeart(grid,11);
                Check(store.Load().Favorites.Any(t=>t.Key==tracks[11].Key)&&grid.Rows[11].Cells[0].Value!.ToString()!.StartsWith("♥"),"Row heart saves the exact clicked song and shows state");
                typeof(DataGridView).GetMethod("OnCellMouseDown",Private,null,[typeof(DataGridViewCellMouseEventArgs)],null)!.Invoke(grid,[new DataGridViewCellMouseEventArgs(2,12,10,10,new MouseEventArgs(MouseButtons.Right,1,10,10,0))]);
                ((ToolStripMenuItem)grid.ContextMenuStrip!.Items[1]).PerformClick();
                Check(store.Load().Favorites.Any(t=>t.Key==tracks[12].Key),"Right-click favorites acts on the row under the pointer");
                typeof(MusicPage).GetField("currentTrack",Private)!.SetValue(page,tracks[11]);Call(page,"UpdateFavoriteIndicators");grid.CurrentCell=grid.Rows[13].Cells[2];Field<Button>(page,"favoritePlayingButton").PerformClick();
                var current=store.Load();Check(!current.Favorites.Any(t=>t.Key==tracks[11].Key)&&!current.Favorites.Any(t=>t.Key==tracks[13].Key),"Player favorite acts on current song instead of the selected search row");
                grid.FirstDisplayedScrollingRowIndex=8;int top=grid.FirstDisplayedScrollingRowIndex;
                Call(page,"UpdateRow",tracks[13],"已验证播放状态");Field<Button>(page,"favoritesButton").PerformClick();int before=grid.Rows.Count;string removed=((MusicTrack)grid.Rows[0].Tag!).Key;ClickHeart(grid,0);
                Check(grid.Rows.Count==before-1&&!store.Load().Favorites.Any(t=>t.Key==removed),"Removing a favorite immediately refreshes the favorites page and disk");
                Field<Button>(page,"recentButton").PerformClick();Field<Button>(page,"searchResultsButton").PerformClick();
                Check(grid.Rows.Count==40&&((MusicTrack)grid.CurrentRow!.Tag!).Key==tracks[13].Key&&grid.FirstDisplayedScrollingRowIndex==top,"Search tab restores result list, selection and scroll after other tabs");
                Check(grid.CurrentRow!.Cells["Playback"].Value!.ToString()=="已验证播放状态","Playback availability survives tab changes");
                Field<Button>(page,"favoritesButton").PerformClick();int favoriteRows=grid.Rows.Count;
                var next=tracks.Skip(20).Take(10).ToList();Call(page,"CacheSearchResults",next,"新查询完成","下一次搜索",1);
                Check(grid.Rows.Count==favoriteRows&&Field<MusicView>(page,"currentView")==MusicView.Favorites,"A completed background search does not pull the user out of favorites");
                Field<Button>(page,"searchResultsButton").PerformClick();Check(grid.Rows.Count==10&&((MusicTrack)grid.Rows[0].Tag!).Key==tracks[20].Key,"New results appear in the search tab without another request");
                Directory.CreateDirectory(Path.Combine(folder,"music-library.json.tmp"));ClickHeart(grid,0);
                Check(!store.Load().Favorites.Any(t=>t.Key==tracks[20].Key)&&!Field<MusicLibrary>(page,"library").Favorites.Any(t=>t.Key==tracks[20].Key)&&Field<Label>(page,"status").Text.StartsWith("音乐记录保存失败"),"Failed save rolls back favorite state and reports failure instead of success");
                Directory.Delete(Path.Combine(folder,"music-library.json.tmp"));
                using var restored=new MusicPage(folder);var restoredGrid=Field<DataGridView>(restored,"grid");
                Check(restoredGrid.Rows.Count==10&&Field<TextBox>(restored,"query").Text=="下一次搜索"&&Field<ComboBox>(restored,"source").SelectedIndex==1,"Results, keyword and selected source survive page recreation");
                Check(!restored.EngineCreated&&!page.EngineCreated,"All favorite and tab operations remain on-demand without audio activation");
                var upper=new MusicTrack("kugou","ABCD","Title","","",0,"");Check(upper.Key==(upper with{Id="abcd"}).Key,"Hash case differences do not create duplicate favorites");
            }
            catch(Exception ex){result=1;report.Add(ex.ToString());}
            finally{form.Close();}
        };
        form.Shown+=(_,_)=>timer.Start();
        try{Application.Run(form);return result;}
        finally{File.WriteAllLines(Path.Combine(AppContext.BaseDirectory,"music-view-checks.txt"),report);var full=Path.GetFullPath(folder);if(full.StartsWith(Path.GetFullPath(Path.GetTempPath()),StringComparison.OrdinalIgnoreCase)&&Directory.Exists(full))Directory.Delete(full,true);}
    }
}
