using System.Diagnostics;
using System.Text.Json;

namespace OrbitToolbox;
internal enum MusicView { Search, Favorites, Recent, Imported, Playlist }
internal sealed class MusicPage : UserControl
{
    readonly MusicSources sources;
    readonly MusicAccounts accounts;
    MusicAccountWindow? accountWindow;
    CancellationTokenSource? accountCts;
    readonly Dictionary<string,string> accessStates=[];
    readonly AudioEngine audio = new();
    readonly MusicPlaybackOrder playbackOrder=new();
    readonly ComboBox playbackMode=new(){Width=150,DropDownStyle=ComboBoxStyle.DropDownList,BackColor=Ui.Card,ForeColor=Ui.Text,FlatStyle=FlatStyle.Flat,DrawMode=DrawMode.OwnerDrawFixed,AccessibleName="播放模式"};
    readonly MusicVisualizer? visualizer;
    DesktopLyrics? desktopLyrics;
    readonly Button desktopLyricsButton;
    bool desktopLyricsEnabled,lyricsLoading;
    readonly System.Windows.Forms.Timer clock=new(){Interval=350};
    readonly MusicLibraryStore store;
    readonly MusicCacheService? cache;
    readonly DataGridView grid=NetSentinel.Theme.Grid();
    readonly TextBox query=new(){Width=290,MaxLength=100,PlaceholderText="搜索歌曲 / 歌手",BackColor=Ui.Card,ForeColor=Ui.Text,BorderStyle=BorderStyle.FixedSingle};
    readonly ComboBox source=new(){Width=150,DropDownStyle=ComboBoxStyle.DropDownList,BackColor=Ui.Card,ForeColor=Ui.Text};
    readonly Label status=Ui.Label("输入关键词开始。四站搜索聚合；汽水支持导入官方歌曲分享链接。",9,Ui.Muted), now=Ui.Label("♫  星环音乐",14,Ui.Text,true), detail=Ui.Label("点击播放后才激活音频引擎",9,Ui.Muted), lyric=Ui.Label("选择一首歌，开始听。",15,Ui.Purple,true), time=Ui.Label("00:00 / 00:00",9,Ui.Muted);
    readonly TrackBar seek=new(){Minimum=0,Maximum=1000,TickStyle=TickStyle.None,Height=30,BackColor=Ui.Side};
    readonly Button searchButton;
    readonly Button pause;
    readonly Button searchResultsButton, favoritesButton, recentButton, importedButton, favoritePlayingButton;
    readonly ComboBox playlistPicker=new(){Width=220,DropDownStyle=ComboBoxStyle.DropDownList,BackColor=Ui.Card,ForeColor=Ui.Text,FlatStyle=FlatStyle.Flat,DrawMode=DrawMode.OwnerDrawFixed};
    readonly Button renamePlaylistButton,deletePlaylistButton,removePlaylistTrackButton;
    string? activePlaylistId;
    sealed record PlaylistChoice(string Id,string Name,int Count)
    {
        public override string ToString()=>Name+(Id.Length==0?" · 默认":"")+" ("+Count+")";
    }
    readonly Dictionary<string, (string? Key, int Row, int Top)> bookmarks = [];
    readonly Dictionary<string, string> playbackStates = [];
    MusicView currentView = MusicView.Search;
    MusicLibrary library = new();
    List<MusicTrack> visible=[];List<MusicTrack> queue=[];
    IReadOnlyList<LyricLine> lyrics=[];
    MusicTrack? playing, currentTrack;
    PlayResource? resource;
    CancellationTokenSource? searchCts,playCts,lyricCts;
    bool disposed,seeking;int lastState;
    long lastCompletion;
    readonly bool test;
    public bool EngineCreated=>audio.Created;
    public event Action? ReleaseRequested;
    public event Action? ShowMusicRequested;
    public MusicPage(string folder,bool testMode=false,MusicCacheService? cacheService=null)
    {
        cache=cacheService;test=testMode;Dock=DockStyle.Fill;BackColor=Ui.Bg;ForeColor=Ui.Text;Font=Ui.Font();Padding=new(24,16,24,16);
        accounts=new MusicAccounts(folder);sources=new MusicSources(accounts:accounts);
        store = new MusicLibraryStore(folder); library = store.Load();
        var layout=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=2,RowCount=7};
        layout.ColumnStyles.Add(new(SizeType.Percent,100));layout.ColumnStyles.Add(new(SizeType.Absolute,0));
        foreach(int h in new[]{84,48,46,42})layout.RowStyles.Add(new(SizeType.Absolute,h));layout.RowStyles.Add(new(SizeType.Percent,100));layout.RowStyles.Add(new(SizeType.Absolute,86));layout.RowStyles.Add(new(SizeType.Absolute,124));
        var intro=new Panel{Dock=DockStyle.Fill,BackColor=Color.FromArgb(35,29,55),Padding=new(18,5,10,5),Margin=new(0,0,0,12)};
        var title=Ui.Label("♫  星环音乐     随心发现，随时开听。",19,Ui.Text,true);title.Dock=DockStyle.Top;title.Height=42;
        var sub=Ui.Label("网易云 / 酷狗 / 酷我 / 咪咕 / 汽水    ·    多源探索    ·    本地收藏",9,Ui.Purple);sub.Dock=DockStyle.Fill;intro.Controls.Add(sub);intro.Controls.Add(title);layout.Controls.Add(intro,0,0);
        var bar=new FlowLayoutPanel{Dock=DockStyle.Fill,WrapContents=false};source.FlatStyle=FlatStyle.Flat;source.DrawMode=DrawMode.OwnerDrawFixed;source.DrawItem+=(_,e)=>{e.DrawBackground();if(e.Index>=0)TextRenderer.DrawText(e.Graphics,source.Items[e.Index]!.ToString(),source.Font,e.Bounds,Ui.Text,TextFormatFlags.VerticalCenter);};source.Items.AddRange(["全部可搜索音源","网易云","酷狗","酷我","咪咕"]);source.SelectedIndex=0;source.Margin=new(0,5,12,0);query.Margin=new(0,5,12,0);bar.Controls.Add(source);bar.Controls.Add(query);
        searchButton=Ui.Button("搜索",()=>_=Search(),true);bar.Controls.Add(searchButton);bar.Controls.Add(Ui.Button("导入汽水链接",()=>_=ImportShare()));bar.Controls.Add(Ui.Button("导入本地音乐",ImportLocal));layout.Controls.Add(bar,0,1);
        var tabs=new FlowLayoutPanel{Dock=DockStyle.Fill,WrapContents=false};
        searchResultsButton = Ui.Button("搜索结果", () => ShowView(MusicView.Search));
        favoritesButton = Ui.Button("我的收藏", () => ShowView(MusicView.Favorites));
        recentButton = Ui.Button("最近播放", () => ShowView(MusicView.Recent));
        importedButton = Ui.Button("导入歌曲", () => ShowView(MusicView.Imported));
        foreach (var button in new[] { searchResultsButton, favoritesButton, recentButton, importedButton }) { button.Width = 118; tabs.Controls.Add(button); }
        var cacheButton=Ui.Button("离线缓存",()=>cache?.ShowWindow(FindForm()!));cacheButton.Width=100;cacheButton.Enabled=cache!=null;tabs.Controls.Add(cacheButton);
        tabs.Controls.Add(Ui.Button("音源状态",ShowSources));tabs.Controls.Add(Ui.Button("停止并释放",()=>ReleaseRequested?.Invoke()));foreach(Button button in tabs.Controls.OfType<Button>()){button.Width=button==cacheButton?100:112;button.Margin=new(0,0,6,0);}layout.Controls.Add(tabs,0,2);
        status.Dock=DockStyle.Fill;status.AutoEllipsis=true;layout.Controls.Add(status,0,3);
        visualizer=new MusicVisualizer(()=>playing!=null && audio.State==3){Dock=DockStyle.Fill,Margin=new(12,0,0,8)};
        layout.Controls.Add(visualizer,1,0);layout.SetRowSpan(visualizer,4);
        void FitVisualizer()
        {
            // Keep search actions and tabs usable; give the instrument its own row in narrow windows.
            int width=layout.ClientSize.Width;
            bool wide=width>=1420;
            layout.ColumnStyles[1].Width=wide?(layout.ClientSize.Width*0.40f):0;
            layout.SetColumnSpan(intro,wide?1:2);
            if(wide){layout.SetCellPosition(visualizer,new(1,0));layout.SetRowSpan(visualizer,4);intro.Visible=true;}
            else{layout.SetRowSpan(visualizer,1);layout.SetCellPosition(visualizer,new(0,0));intro.Visible=false;}
            layout.SetColumnSpan(visualizer,wide?1:2);
            layout.RowStyles[0].Height=(wide?84:164)*(DeviceDpi/96f);
        }
        layout.SizeChanged+=(_,_)=>FitVisualizer();
        grid.Columns.Add(new DataGridViewButtonColumn { Name = "Favorite", HeaderText = "收藏", FillWeight = 65, MinimumWidth = 86, FlatStyle = FlatStyle.Flat });
        foreach(var (name,weight) in new[]{("来源",65f),("歌曲",190f),("歌手",135f),("专辑",130f),("原曲时长",65f),("播放状态",170f)})NetSentinel.Theme.Column(grid,name,weight);
        grid.Columns[grid.Columns.Count - 1].Name = "Playback";
        grid.Columns.Add(new DataGridViewButtonColumn{Name="Account",HeaderText="平台账号",FillWeight=100,MinimumWidth=112,FlatStyle=FlatStyle.Flat});
        NetSentinel.Theme.Column(grid,"备注",150f);grid.Columns[grid.Columns.Count-1].Name="Remarks";
        grid.RowTemplate.Height=40;grid.CellDoubleClick+=(_,e)=>{if(e.RowIndex>=0 && e.ColumnIndex != 0 && e.ColumnIndex!=grid.Columns["Account"]!.Index)_=PlaySelected();};
        grid.CellContentClick+=(_,e)=>{if(e.RowIndex>=0 && e.ColumnIndex==grid.Columns["Account"]!.Index && grid.Rows[e.RowIndex].Tag is MusicTrack track && NeedsAccount(track))_=OpenAccount(track);};
        grid.CellContentClick += (_,e) => { if(e.RowIndex>=0 && e.ColumnIndex==0 && grid.Rows[e.RowIndex].Tag is MusicTrack track) ToggleFavorite(track); };
        grid.CellMouseDown += (_,e) => { if(e.RowIndex>=0 && e.Button==MouseButtons.Right) { grid.ClearSelection(); grid.CurrentCell=grid.Rows[e.RowIndex].Cells[Math.Max(1,e.ColumnIndex)]; grid.Rows[e.RowIndex].Selected=true; } };
        var menu=new ContextMenuStrip();menu.Items.Add("播放 / 检查权限",null,(_,_)=>_=PlaySelected());menu.Items.Add("收藏 / 取消收藏所选歌曲",null,(_,_)=>ToggleFavorite(Selected));menu.Items.Add("查看歌词",null,(_,_)=>_=ShowLyrics());menu.Items.Add("打开官方网站",null,(_,_)=>OpenSite());grid.ContextMenuStrip=menu;grid.Disposed+=(_,_)=>menu.Dispose();
        var addToPlaylist=new ToolStripMenuItem("加入歌单");menu.Items.Add(addToPlaylist);
        var removeFromPlaylist=menu.Items.Add("从当前歌单移出",null,(_,_)=>RemovePlaylistTrack(Selected));
        var renameTrack=menu.Items.Add("修改歌曲名称…",null,(_,_)=>PromptTrackName());
        var login=menu.Items.Add("登录此平台 / 重新检查权限…",null,(_,_)=>{if(Selected is {} track)_=OpenAccount(track);});
        menu.Opening+=(_,_)=>
        {
            login.Visible=Selected is {} accountTrack && MusicAccounts.Supports(accountTrack.Source);
            renameTrack.Visible=currentView==MusicView.Favorites;
            renameTrack.Enabled=CanRenameTrack(Selected);
            renameTrack.ToolTipText=renameTrack.Enabled?"修改显示名称，原名保存在备注中":"歌曲完成本地缓存后可改名";
            foreach(ToolStripItem item in addToPlaylist.DropDownItems.Cast<ToolStripItem>().ToArray())item.Dispose();addToPlaylist.DropDownItems.Clear();
            var selected=Selected;addToPlaylist.Enabled=selected!=null;
            foreach(var target in PlaylistChoices())addToPlaylist.DropDownItems.Add(target.ToString(),null,(_,_)=>AddPlaylistTrack(target.Id,selected));
            addToPlaylist.DropDownItems.Add(new ToolStripSeparator());addToPlaylist.DropDownItems.Add("新建歌单并加入…",null,(_,_)=>PromptPlaylist(false,selected));
            removeFromPlaylist.Visible=currentView is MusicView.Favorites or MusicView.Playlist;
        };
        var songArea=new Panel{Dock=DockStyle.Fill,Margin=new(0)};
        var playlistBar=new FlowLayoutPanel{Dock=DockStyle.Top,Height=46,WrapContents=false,Padding=new(0,3,0,0)};
        var playlistLabel=Ui.Label("我的歌单",9,Ui.Muted);playlistLabel.Size=new(70,30);playlistBar.Controls.Add(playlistLabel);playlistPicker.Margin=new(0,2,10,0);playlistBar.Controls.Add(playlistPicker);
        playlistPicker.DrawItem+=(_,e)=>{using var bg=new SolidBrush(Ui.Card);e.Graphics.FillRectangle(bg,e.Bounds);if(e.Index>=0)TextRenderer.DrawText(e.Graphics,playlistPicker.Items[e.Index]!.ToString(),playlistPicker.Font,e.Bounds,Ui.Text,TextFormatFlags.VerticalCenter|TextFormatFlags.EndEllipsis);e.DrawFocusRectangle();};
        playlistPicker.SelectionChangeCommitted+=(_,_)=>{if(playlistPicker.SelectedItem is PlaylistChoice p)OpenPlaylist(p.Id);};
        var createPlaylistButton=Ui.Button("＋ 新建歌单",()=>PromptPlaylist(false));createPlaylistButton.Width=110;playlistBar.Controls.Add(createPlaylistButton);
        renamePlaylistButton=Ui.Button("重命名",()=>PromptPlaylist(true));renamePlaylistButton.Width=82;playlistBar.Controls.Add(renamePlaylistButton);
        deletePlaylistButton=Ui.Button("删除歌单",()=>
        {
            if(playlistPicker.SelectedItem is PlaylistChoice {Id.Length:>0} p && MessageBox.Show(FindForm(),"删除歌单“"+p.Name+"”？歌单内的歌曲文件和其他歌单会保留。","删除歌单",MessageBoxButtons.OKCancel,MessageBoxIcon.Question)==DialogResult.OK)DeletePlaylist(p.Id);
        });deletePlaylistButton.Width=96;playlistBar.Controls.Add(deletePlaylistButton);
        var addPlaylistTrackButton=Ui.Button("加入歌单 ▾",()=>{});addPlaylistTrackButton.Width=106;playlistBar.Controls.Add(addPlaylistTrackButton);
        var addMenu=new ContextMenuStrip();addPlaylistTrackButton.Disposed+=(_,_)=>addMenu.Dispose();
        addMenu.Opening+=(_,e)=>
        {
            foreach(ToolStripItem item in addMenu.Items.Cast<ToolStripItem>().ToArray())item.Dispose();addMenu.Items.Clear();
            var selected=Selected;if(selected==null){status.Text="请先选择一首歌曲，再加入歌单。";e.Cancel=true;return;}
            foreach(var target in PlaylistChoices())addMenu.Items.Add(target.ToString(),null,(_,_)=>AddPlaylistTrack(target.Id,selected));
            addMenu.Items.Add(new ToolStripSeparator());addMenu.Items.Add("新建歌单并加入…",null,(_,_)=>PromptPlaylist(false,selected));
        };
        addPlaylistTrackButton.Click+=(_,_)=>addMenu.Show(addPlaylistTrackButton,new Point(0,addPlaylistTrackButton.Height));
        removePlaylistTrackButton=Ui.Button("移出歌单",()=>RemovePlaylistTrack(Selected));removePlaylistTrackButton.Width=96;playlistBar.Controls.Add(removePlaylistTrackButton);
        songArea.Controls.Add(grid);songArea.Controls.Add(playlistBar);layout.Controls.Add(songArea,0,4);layout.SetColumnSpan(songArea,2);
        var lyricPanel=new Panel{Dock=DockStyle.Fill,Padding=new(12),BackColor=Ui.Side,Margin=new(0,12,0,10)};lyric.Dock=DockStyle.Fill;lyric.TextAlign=ContentAlignment.MiddleCenter;lyric.AutoEllipsis=true;lyricPanel.Controls.Add(lyric);layout.Controls.Add(lyricPanel,0,5);layout.SetColumnSpan(lyricPanel,2);
        desktopLyricsButton=Ui.Button("桌面歌词：关",ToggleDesktopLyrics);desktopLyricsButton.Width=116;desktopLyricsButton.Dock=DockStyle.Right;lyricPanel.Controls.Add(desktopLyricsButton);
        var bottom=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=3,BackColor=Ui.Side,Padding=new(14,3,14,0)};
        bottom.RowStyles.Add(new(SizeType.Absolute,32));bottom.RowStyles.Add(new(SizeType.Absolute,24));bottom.RowStyles.Add(new(SizeType.Absolute,54));
        var labels=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=3};labels.ColumnStyles.Add(new(SizeType.Percent,100));labels.ColumnStyles.Add(new(SizeType.Absolute,158));labels.ColumnStyles.Add(new(SizeType.Absolute,135));now.Dock=DockStyle.Fill;time.Dock=DockStyle.Fill;time.TextAlign=ContentAlignment.MiddleRight;labels.Controls.Add(now,0,0);labels.Controls.Add(playbackMode,1,0);labels.Controls.Add(time,2,0);bottom.Controls.Add(labels,0,0);
        playbackMode.Items.AddRange(["列表顺序循环","列表随机","单曲循环"]);playbackMode.SelectedIndex=(int)library.PlaybackMode;
        playbackMode.DrawItem+=(_,e)=>{using var bg=new SolidBrush(Ui.Card);e.Graphics.FillRectangle(bg,e.Bounds);if(e.Index>=0)TextRenderer.DrawText(e.Graphics,playbackMode.Items[e.Index]!.ToString(),playbackMode.Font,e.Bounds,Ui.Cyan,TextFormatFlags.VerticalCenter|TextFormatFlags.EndEllipsis);e.DrawFocusRectangle();};
        playbackMode.SelectionChangeCommitted+=(_,_)=>SetPlaybackMode((MusicPlaybackMode)playbackMode.SelectedIndex);
        detail.Dock=DockStyle.Fill;bottom.Controls.Add(detail,0,1);
        var controls=new FlowLayoutPanel{Dock=DockStyle.Fill,WrapContents=false,Padding=new(0,8,0,0)};
        controls.Controls.Add(Ui.Button("播放所选",()=>_=PlaySelected(),true));controls.Controls.Add(Ui.Button("上一首",()=>_=Skip(-1)));pause=Ui.Button("播放 / 暂停",()=>audio.PauseResume());controls.Controls.Add(pause);controls.Controls.Add(Ui.Button("下一首",()=>_=Skip(1)));favoritePlayingButton=Ui.Button("♡ 收藏当前",()=>ToggleFavorite(currentTrack));favoritePlayingButton.Enabled=false;controls.Controls.Add(favoritePlayingButton);controls.Controls.Add(Ui.Button("官方网站",OpenSite));controls.Controls.Add(Ui.Button("歌词",()=>_=ShowLyrics()));
        int[] buttonWidths=[88,60,90,60,98,96,60];int bi=0;foreach(Button b in controls.Controls.OfType<Button>())b.Width=buttonWidths[bi++];
        seek.Width=150;seek.MouseDown+=(_,_)=>seeking=true;seek.MouseUp+=(_,_)=>{if(resource!=null){double max=resource.PreviewLimit??audio.Duration;if(max>0)audio.Seek(seek.Value/1000d*max);}seeking=false;};controls.Controls.Add(seek);
        var volume=new TrackBar{Width=80,Minimum=0,Maximum=100,Value=65,TickStyle=TickStyle.None,BackColor=Ui.Side};volume.ValueChanged+=(_,_)=>audio.Volume(volume.Value);controls.Controls.Add(volume);bottom.Controls.Add(controls,0,2);layout.Controls.Add(bottom,0,6);Controls.Add(layout);
        layout.SetColumnSpan(bottom,2);
        query.KeyDown+=(_,e)=>{if(e.KeyCode==Keys.Enter){_=Search();e.SuppressKeyPress=true;}};
        clock.Tick+=(_,_)=>Tick();clock.Start();
        query.Text = library.LastSearchQuery; source.SelectedIndex = library.LastSearchSource;
        if(test)LoadDemo();else ShowView(library.LastSearchResults.Count > 0 ? MusicView.Search : MusicView.Recent, false);
        if(store.Error != null)status.Text=store.Error;
    }
    protected override void OnVisibleChanged(EventArgs e){base.OnVisibleChanged(e);visualizer?.UpdateAnimation();}
    protected override void OnParentChanged(EventArgs e){base.OnParentChanged(e);visualizer?.UpdateAnimation();}
    MusicTrack? Selected=>grid.CurrentRow?.Tag as MusicTrack;
    async Task Search()
    {
        string keyword=query.Text.Trim();if(keyword.Length==0){status.Text="请输入歌曲名或歌手名。";return;}
        searchCts?.Cancel();searchCts?.Dispose();var cts=searchCts=new();ShowView(MusicView.Search);searchButton.Enabled=false;status.Text="正在查询音源…";
        int searchedSource=source.SelectedIndex;
        string[] ids=source.SelectedIndex==0?["netease","kugou","kuwo","migu"]:[new[]{"netease","kugou","kuwo","migu"}[source.SelectedIndex-1]];
        try
        {
            var results=await Task.WhenAll(ids.Select(id=>sources.Search(id,keyword,cts.Token)));
            if(disposed || cts.IsCancellationRequested)return;
            // Keep source versions distinct; a cover and an original are never silently substituted.
            var tracks=results.SelectMany(r=>r.Tracks).DistinctBy(t=>t.Key).ToList();
            CacheSearchResults(tracks, string.Join("   |   ",results.Select(r=>r.Message)), keyword, searchedSource);
        }
        catch(OperationCanceledException){}
        catch(Exception ex){if(!disposed)status.Text="搜索失败："+ex.Message;}
        finally{if(!disposed && searchCts==cts)searchButton.Enabled=true;}
    }
    bool IsFavorite(MusicTrack track) => library.Favorites.Any(t => t.Key == track.Key);
    string ViewKey=>currentView==MusicView.Playlist?"Playlist:"+activePlaylistId:currentView.ToString();
    void RememberView()
    {
        bookmarks[ViewKey] = (Selected?.Key, grid.CurrentRow?.Index ?? 0, Math.Max(0, grid.FirstDisplayedScrollingRowIndex));
    }
    void ShowView(MusicView view, bool remember = true)
    {
        if (remember) RememberView(); currentView = view;
        var playlist=library.Playlists.FirstOrDefault(p=>p.Id==activePlaylistId);
        IEnumerable<MusicTrack> tracks = view switch { MusicView.Favorites => library.Favorites, MusicView.Playlist => playlist?.Tracks??[], MusicView.Recent => library.Recent, MusicView.Imported => library.Imported, _ => library.LastSearchResults };
        string message = view switch { MusicView.Favorites => "我的收藏 · 点击 ♥ 可取消收藏 · 右键已缓存歌曲可改名，原名保存在备注", MusicView.Playlist => (playlist?.Name??"歌单")+" · 双击播放 · 右键歌曲可加入其他歌单", MusicView.Recent => "最近播放 · 双击播放", MusicView.Imported => "导入歌曲 · 本地音乐与汽水分享", _ => library.LastSearchQuery.Length == 0 ? "搜索结果 · 输入歌曲或歌手开始搜索" : "搜索结果 · “" + library.LastSearchQuery + "”  ·  " + library.LastSearchMessage };
        visible = tracks.Select(library.Named).ToList(); grid.Rows.Clear();
        foreach (var track in visible)
        {
            int row = grid.Rows.Add(IsFavorite(track) ? "♥ 已收藏" : "♡ 收藏", track.SourceName, track.Title, track.Artist, track.Album, Format(track.Duration),PlaybackMessage(track),"",track.OriginalTitle.Length>0?"原名："+track.OriginalTitle:"");
            SetAccountCell(grid.Rows[row],track);
            grid.Rows[row].Cells["Remarks"].ToolTipText=track.OriginalTitle.Length>0?"原名："+track.OriginalTitle:"";
            grid.Rows[row].Tag = track; grid.Rows[row].Cells[0].Style.ForeColor = IsFavorite(track) ? Ui.Pink : Ui.Muted;
        }
        status.Text = message + "   ·   " + visible.Count + " 首";
        if (grid.Rows.Count > 0)
        {
            var bookmark = bookmarks.GetValueOrDefault(ViewKey); int selected = visible.FindIndex(t => t.Key == bookmark.Key);
            if (selected < 0) selected = Math.Clamp(bookmark.Row, 0, visible.Count - 1);
            grid.ClearSelection(); grid.CurrentCell = grid.Rows[selected].Cells[1]; grid.Rows[selected].Selected = true;
            if (grid.IsHandleCreated) grid.FirstDisplayedScrollingRowIndex = Math.Clamp(bookmark.Top, 0, grid.Rows.Count - 1);
        }
        UpdateTabs(); UpdateFavoriteIndicators();
    }
    void UpdateTabs()
    {
        searchResultsButton.Text = "搜索结果 (" + library.LastSearchResults.Count + ")";
        favoritesButton.Text = "我的收藏 (" + library.Favorites.Count + ")";
        recentButton.Text = "最近播放 (" + library.Recent.Count + ")";
        importedButton.Visible = library.Imported.Count > 0;
        foreach (var (button, view) in new[] { (searchResultsButton, MusicView.Search), (favoritesButton, MusicView.Favorites), (recentButton, MusicView.Recent), (importedButton, MusicView.Imported) })
        { button.BackColor = currentView == view ? Ui.Purple : Ui.Card; button.ForeColor = currentView == view ? Ui.Bg : Ui.Text; }
        RefreshPlaylistPicker();
    }
    void CacheSearchResults(List<MusicTrack> tracks, string message, string keyword, int searchedSource)
    {
        library.LastSearchResults = tracks; library.LastSearchMessage = message; library.LastSearchQuery = keyword; library.LastSearchSource = searchedSource;
        bookmarks.Remove(MusicView.Search.ToString()); bool saved = Save();
        if (currentView == MusicView.Search) ShowView(MusicView.Search, false); else UpdateTabs();
        if (!saved) status.Text = store.Error;
    }
    IEnumerable<PlaylistChoice> PlaylistChoices()=>new[]{new PlaylistChoice("","我的收藏",library.Favorites.Count)}.Concat(library.Playlists.Select(p=>new PlaylistChoice(p.Id,p.Name,p.Tracks.Count)));
    void RefreshPlaylistPicker()
    {
        string chosen=currentView==MusicView.Favorites?"":currentView==MusicView.Playlist?activePlaylistId??"":(playlistPicker.SelectedItem as PlaylistChoice)?.Id??"";
        playlistPicker.BeginUpdate();playlistPicker.Items.Clear();
        foreach(var choice in PlaylistChoices())playlistPicker.Items.Add(choice);
        playlistPicker.SelectedIndex=0;
        for(int i=0;i<playlistPicker.Items.Count;i++)if(playlistPicker.Items[i] is PlaylistChoice choice && choice.Id==chosen){playlistPicker.SelectedIndex=i;break;}
        playlistPicker.EndUpdate();
        bool custom=playlistPicker.SelectedItem is PlaylistChoice {Id.Length:>0};renamePlaylistButton.Enabled=deletePlaylistButton.Enabled=custom;
        removePlaylistTrackButton.Enabled=currentView is MusicView.Favorites or MusicView.Playlist;
    }
    void OpenPlaylist(string id)
    {
        if(id.Length==0){ShowView(MusicView.Favorites);return;}
        if(!library.Playlists.Any(p=>p.Id==id))return;
        RememberView();activePlaylistId=id;ShowView(MusicView.Playlist,false);
    }
    bool ValidPlaylistName(string name,string? excluding=null)
    {
        if(name.Length==0 || name.Length>40){status.Text="歌单名称请输入 1 到 40 个字符。";return false;}
        if(name.Equals("我的收藏",StringComparison.OrdinalIgnoreCase) || library.Playlists.Any(p=>p.Id!=excluding && p.Name.Equals(name,StringComparison.OrdinalIgnoreCase))){status.Text="已存在同名歌单，请换一个名称。";return false;}
        return true;
    }
    bool CreatePlaylist(string name,MusicTrack? initial=null)
    {
        name=name.Trim();if(!ValidPlaylistName(name))return false;
        var playlist=new MusicPlaylist{Name=name};if(initial!=null)playlist.Tracks.Add(initial);library.Playlists.Add(playlist);
        if(!Save()){library.Playlists.Remove(playlist);return false;}
        OpenPlaylist(playlist.Id);status.Text="已创建歌单："+name+" · 右键歌曲可加入此歌单";return true;
    }
    bool RenamePlaylist(string id,string name)
    {
        var playlist=library.Playlists.FirstOrDefault(p=>p.Id==id);if(playlist==null)return false;
        name=name.Trim();if(!ValidPlaylistName(name,id))return false;
        string previous=playlist.Name;playlist.Name=name;
        if(!Save()){playlist.Name=previous;return false;}
        if(currentView==MusicView.Playlist && activePlaylistId==id)ShowView(MusicView.Playlist);else RefreshPlaylistPicker();
        status.Text="歌单已重命名："+name;return true;
    }
    bool DeletePlaylist(string id)
    {
        int index=library.Playlists.FindIndex(p=>p.Id==id);if(index<0)return false;
        var playlist=library.Playlists[index];library.Playlists.RemoveAt(index);
        if(!Save()){library.Playlists.Insert(index,playlist);return false;}
        if(currentView==MusicView.Playlist && activePlaylistId==id)ShowView(MusicView.Favorites);else RefreshPlaylistPicker();
        bookmarks.Remove("Playlist:"+id);status.Text="已删除歌单："+playlist.Name;return true;
    }
    bool AddPlaylistTrack(string id,MusicTrack? track)
    {
        if(track==null){status.Text="请先选择一首歌曲，再加入歌单。";return false;}
        var playlist=library.Playlists.FirstOrDefault(p=>p.Id==id);
        var tracks=id.Length==0?library.Favorites:playlist?.Tracks;if(tracks==null)return false;
        if(tracks.Any(t=>t.Key==track.Key)){status.Text="这首歌曲已在歌单中。";return true;}
        tracks.Add(track);if(!Save()){tracks.Remove(track);return false;}
        if(id.Length==0)cache?.SyncFavorites();
        if(id.Length==0 && currentView==MusicView.Favorites || currentView==MusicView.Playlist && activePlaylistId==id)ShowView(currentView);else{UpdateTabs();UpdateFavoriteIndicators();}
        status.Text="已加入“"+(playlist?.Name??"我的收藏")+"”："+track.Title;return true;
    }
    bool RemovePlaylistTrack(MusicTrack? track)
    {
        if(track==null)return false;
        if(currentView==MusicView.Favorites){if(IsFavorite(track))ToggleFavorite(track);return !IsFavorite(track);}
        if(currentView!=MusicView.Playlist)return false;
        var playlist=library.Playlists.FirstOrDefault(p=>p.Id==activePlaylistId);if(playlist==null)return false;
        var previous=playlist.Tracks;playlist.Tracks=previous.Where(t=>t.Key!=track.Key).ToList();
        if(!Save()){playlist.Tracks=previous;return false;}
        ShowView(MusicView.Playlist);status.Text="已从“"+playlist.Name+"”移出："+track.Title;return true;
    }
    void PromptPlaylist(bool rename,MusicTrack? initial=null)
    {
        var target=playlistPicker.SelectedItem as PlaylistChoice;
        if(rename && (target==null || target.Id.Length==0))return;
        using var dialog=new Form{Text=rename?"重命名歌单":"新建歌单",ClientSize=new(440,175),StartPosition=FormStartPosition.CenterParent,FormBorderStyle=FormBorderStyle.FixedDialog,MaximizeBox=false,MinimizeBox=false,BackColor=Ui.Bg,ForeColor=Ui.Text,Font=Ui.Font()};
        var label=Ui.Label("歌单名称",10,Ui.Text);label.SetBounds(20,12,400,25);dialog.Controls.Add(label);
        var input=new TextBox{Text=rename?target!.Name:"",MaxLength=40,BackColor=Ui.Card,ForeColor=Ui.Text};input.SetBounds(20,44,400,30);dialog.Controls.Add(input);
        var error=Ui.Label("",9,Ui.Pink);error.SetBounds(20,78,400,28);dialog.Controls.Add(error);
        var submit=Ui.Button(rename?"保存名称":"创建歌单",()=>
        {
            bool saved=rename?RenamePlaylist(target!.Id,input.Text):CreatePlaylist(input.Text,initial);
            if(saved)dialog.DialogResult=DialogResult.OK;else{error.Text=status.Text;input.Focus();}
        },true);submit.Location=new(20,120);dialog.Controls.Add(submit);dialog.AcceptButton=submit;
        var cancel=Ui.Button("取消",()=>dialog.DialogResult=DialogResult.Cancel);cancel.Location=new(150,120);dialog.Controls.Add(cancel);dialog.CancelButton=cancel;
        dialog.Shown+=(_,_)=>{input.Focus();input.SelectAll();};dialog.ShowDialog(FindForm());
    }
    bool CanRenameTrack(MusicTrack? track)=>track!=null && IsFavorite(track) &&
        (track.Source=="local"?File.Exists(track.Id):cache?.FindCompleted(track)!=null);
    bool RenameTrack(MusicTrack? track,string title)
    {
        if(!CanRenameTrack(track)){status.Text="请在我的收藏中选择已缓存到本地的歌曲。";return false;}
        title=title.Trim();
        if(title.Length==0 || title.Length>120 || title.Any(char.IsControl)){status.Text="歌曲名称请输入 1 到 120 个字符，不可包含换行等控制字符。";return false;}
        var named=library.Named(track!);if(named.Title==title)return true;
        var previous=library.TrackNames.GetValueOrDefault(named.Key);
        library.TrackNames[named.Key]=new(title,named.OriginalTitle.Length>0?named.OriginalTitle:named.Title);
        if(!Save()){if(previous==null)library.TrackNames.Remove(named.Key);else library.TrackNames[named.Key]=previous;return false;}
        library.ApplyTrackNames();queue=queue.Select(library.Named).ToList();
        if(currentTrack?.Key==named.Key){currentTrack=library.Named(currentTrack);now.Text=currentTrack.Title+"   /   "+currentTrack.Artist;}
        if(playing?.Key==named.Key){playing=library.Named(playing);UpdateLyric(audio.Position);}
        cache?.SyncFavorites();ShowView(currentView);status.Text="歌曲已改名："+title+" · 原名已保存在备注中";return true;
    }
    void PromptTrackName()
    {
        var track=Selected;if(!CanRenameTrack(track))return;
        track=library.Named(track!);
        using var dialog=new Form{Text="修改歌曲名称",ClientSize=new(480,220),StartPosition=FormStartPosition.CenterParent,FormBorderStyle=FormBorderStyle.FixedDialog,MaximizeBox=false,MinimizeBox=false,BackColor=Ui.Bg,ForeColor=Ui.Text,Font=Ui.Font()};
        var label=Ui.Label("歌曲显示名称",10,Ui.Text);label.SetBounds(20,12,440,26);dialog.Controls.Add(label);
        var input=new TextBox{Text=track.Title,MaxLength=120,BackColor=Ui.Card,ForeColor=Ui.Text};input.SetBounds(20,44,440,30);dialog.Controls.Add(input);
        var original=Ui.Label("备注 · 原名："+(track.OriginalTitle.Length>0?track.OriginalTitle:track.Title),9,Ui.Muted);original.SetBounds(20,80,440,36);original.AutoEllipsis=true;dialog.Controls.Add(original);
        var error=Ui.Label("",9,Ui.Pink);error.SetBounds(20,120,440,38);dialog.Controls.Add(error);
        var submit=Ui.Button("保存名称",()=>{if(RenameTrack(track,input.Text))dialog.DialogResult=DialogResult.OK;else error.Text=status.Text;},true);submit.Location=new(20,170);dialog.Controls.Add(submit);dialog.AcceptButton=submit;
        var cancel=Ui.Button("取消",()=>dialog.DialogResult=DialogResult.Cancel);cancel.Location=new(150,170);dialog.Controls.Add(cancel);dialog.CancelButton=cancel;
        dialog.Shown+=(_,_)=>{input.Focus();input.SelectAll();};dialog.ShowDialog(FindForm());
    }
    void UpdateFavoriteIndicators()
    {
        foreach (DataGridViewRow row in grid.Rows)
            if (row.Tag is MusicTrack track) { row.Cells[0].Value = IsFavorite(track) ? "♥ 已收藏" : "♡ 收藏"; row.Cells[0].Style.ForeColor = IsFavorite(track) ? Ui.Pink : Ui.Muted; }
        favoritePlayingButton.Enabled = currentTrack != null;
        favoritePlayingButton.Text = currentTrack != null && IsFavorite(currentTrack) ? "♥ 已收藏" : "♡ 收藏当前";
    }
    void AddImported(IEnumerable<MusicTrack> tracks, string message)
    {
        library.Imported = tracks.Concat(library.Imported).DistinctBy(t => t.Key).ToList();
        bool saved = Save(); ShowView(MusicView.Imported); if(!saved) status.Text=store.Error; else status.Text=message+"   ·   "+library.Imported.Count+" 首";
    }
    async Task PlaySelected(){if(Selected is {} t){queue=visible.ToList();playbackOrder.Reset();await Play(t);}}
    async Task Play(MusicTrack track)
    {
        track=library.Named(track);
        playCts?.Cancel();playCts?.Dispose();lyricCts?.Cancel();audio.Stop();playing=null;resource=null;lyrics=[];lastState=0;lastCompletion=audio.CompletionVersion;
        var cts=playCts=new();currentTrack=track;lyricsLoading=true;desktopLyrics?.SetLyric(track.Title+" / "+track.Artist,"正在加载歌词…");UpdateFavoriteIndicators();now.Text=track.Title+"   /   "+track.Artist;detail.Text="正在向 "+track.SourceName+" 获取当前播放权限…";lyric.Text="正在准备音频…";
        try
        {
            string? offline=cache?.FindCompleted(track);
            var media=offline!=null?new PlayResource(offline,"available","正在播放本地缓存",track.Duration):await sources.Resolve(track,cts.Token);if(disposed || cts.IsCancellationRequested)return;
            accessStates[track.Key]=media.State;UpdateRow(track,media.Message);detail.Text=track.SourceName+"  ·  "+media.Message;
            if(!media.Playable && track.Source!="local" && offline==null){desktopLyrics?.Hide();lyric.Text="此版本暂时不能在这里播放，可打开官方歌曲页。";return;}
            audio.Play(media.Url!);playing=track;resource=media;lyrics=media.Lyrics??[];lyric.Text=media.State=="preview"?"正在播放平台试听片段":"正在加载音频…";
            ShowDesktopLyrics();UpdateLyric(0);
            library.Recent.RemoveAll(t=>t.Key==track.Key);library.Recent.Insert(0,track);library.Recent=library.Recent.Take(100).ToList();Save();if(currentView==MusicView.Recent)ShowView(MusicView.Recent);else UpdateTabs();
            if(lyrics.Count==0)try{var lines=await sources.Lyrics(track,cts.Token);if(!disposed && !cts.IsCancellationRequested && playing?.Key==track.Key)lyrics=lines;}catch(OperationCanceledException){}catch{}
            if(!disposed && !cts.IsCancellationRequested && playing?.Key==track.Key){lyricsLoading=false;UpdateLyric(audio.Position);}
        }
        catch(OperationCanceledException){}
        catch(Exception ex){if(!disposed && !cts.IsCancellationRequested){desktopLyrics?.Hide();detail.Text="播放失败："+ex.Message;lyric.Text="可换一个来源或打开官方歌曲页。";}}
    }
    void UpdateRow(MusicTrack track,string message){playbackStates[track.Key]=message;foreach(DataGridViewRow r in grid.Rows)if(r.Tag is MusicTrack t && t.Key==track.Key){r.Cells["Playback"].Value=PlaybackMessage(track);SetAccountCell(r,track);}}
    bool NeedsAccount(MusicTrack track)=>MusicAccounts.Supports(track.Source) && cache?.Status(track)!="已缓存本地" && accessStates.GetValueOrDefault(track.Key)!="available";
    string PlaybackMessage(MusicTrack track)
    {
        string? cached=cache?.Status(track);
        if(cached is "已缓存本地" or "本地歌曲" || cached?.StartsWith("静音缓存")==true)return cached;
        return playbackStates.GetValueOrDefault(track.Key,cached??track.Hint);
    }
    void SetAccountCell(DataGridViewRow row,MusicTrack track)
    {
        bool show=NeedsAccount(track);var cell=row.Cells["Account"];
        if(show && cell is not DataGridViewButtonCell)row.Cells["Account"]=new DataGridViewButtonCell{FlatStyle=FlatStyle.Flat};
        else if(!show && cell is DataGridViewButtonCell)row.Cells["Account"]=new DataGridViewTextBoxCell();
        row.Cells["Account"].Value=show?"登录 / 重试":"";row.Cells["Account"].Style.ForeColor=Ui.Cyan;
        row.Cells["Account"].ToolTipText=show?"打开"+track.SourceName+"官方网页，保存登录后重新检查此歌曲权限":"";
    }
    async Task OpenAccount(MusicTrack track)
    {
        if(!MusicAccounts.Supports(track.Source))return;
        if(accountWindow!=null){accountWindow.Activate();return;}
        accountCts?.Dispose();var cts=accountCts=new CancellationTokenSource();
        using var window=new MusicAccountWindow(accounts,track,async()=>
        {
            var media=await sources.Resolve(track,cts.Token);
            if(!disposed && !cts.IsCancellationRequested){accessStates[track.Key]=media.State;UpdateRow(track,media.Message);status.Text=media.Message;cache?.RetrySource(track.Source);}
            return media;
        });
        accountWindow=window;
        try
        {
            var result=window.ShowDialog(FindForm());
            if(!disposed && result==DialogResult.OK && window.Result?.Playable==true){queue=visible.ToList();await Play(track);}
        }
        finally{accountWindow=null;}
    }
    bool SetPlaybackMode(MusicPlaybackMode mode)
    {
        if(!Enum.IsDefined(mode))return false;
        var previous=library.PlaybackMode;library.PlaybackMode=mode;
        if(!Save()){library.PlaybackMode=previous;playbackMode.SelectedIndex=(int)previous;return false;}
        playbackMode.SelectedIndex=(int)mode;playbackOrder.Reset();status.Text="播放模式："+playbackMode.SelectedItem;return true;
    }
    async Task Skip(int delta,bool automatic=false)
    {
        var next=playbackOrder.Next(queue,(playing??currentTrack)?.Key,library.PlaybackMode,delta,automatic);
        if(next!=null)await Play(next);
    }
    void Tick()
    {
        if(cache!=null)foreach(DataGridViewRow row in grid.Rows)if(row.Tag is MusicTrack track){string message=PlaybackMessage(track);if(row.Cells["Playback"].Value?.ToString()!=message)row.Cells["Playback"].Value=message;if((row.Cells["Account"].Value?.ToString()=="登录 / 重试")!=NeedsAccount(track))SetAccountCell(row,track);}
        if(playing==null || resource==null)return;double position=audio.Position,duration=resource.PreviewLimit??(audio.Duration>0?audio.Duration:resource.Duration);
        time.Text=Format(position)+" / "+Format(duration);if(!seeking && duration>0)seek.Value=Math.Clamp((int)(position/duration*1000),0,1000);
        if(resource.PreviewLimit is {} limit && position>=limit){audio.Stop();desktopLyrics?.Hide();lyric.Text="试听结束 · 可前往官方平台继续收听";detail.Text="平台试听已结束";playing=null;return;}
        UpdateLyric(position);
        int state=audio.State;pause.Text=state==3?"暂停":"继续播放";
        if(audio.Error is {} error){detail.Text="音频加载失败："+error;audio.Stop();desktopLyrics?.Hide();playing=null;return;}
        long completion=audio.CompletionVersion;bool ended=state==8 && lastState!=8 || completion!=lastCompletion;lastState=state;lastCompletion=completion;
        if(ended){if(resource.State=="preview"){desktopLyrics?.Hide();lyric.Text="试听结束 · 可前往官方平台继续收听";playing=null;}else if(queue.Count>0)_=Skip(1,true);else{desktopLyrics?.Hide();playing=null;}}
    }
    void ToggleDesktopLyrics()
    {
        desktopLyricsEnabled=!desktopLyricsEnabled;desktopLyricsButton.Text=desktopLyricsEnabled?"桌面歌词：开":"桌面歌词：关";
        if(desktopLyricsEnabled){ShowDesktopLyrics();if(playing!=null)UpdateLyric(audio.Position);}else desktopLyrics?.Hide();
    }
    void ShowDesktopLyrics()
    {
        if(!desktopLyricsEnabled || test || playing==null)return;
        if(desktopLyrics==null)
        {
            desktopLyrics=new DesktopLyrics();desktopLyrics.OpenMusicRequested+=()=>ShowMusicRequested?.Invoke();
            desktopLyrics.Dismissed+=()=>{desktopLyricsEnabled=false;desktopLyricsButton.Text="桌面歌词：关";};
        }
        if(!desktopLyrics.Visible)desktopLyrics.Show();
    }
    internal static string LyricAt(IReadOnlyList<LyricLine> lines,double position,bool loading,string title)
    {
        var usable=lines.Where(l=>!string.IsNullOrWhiteSpace(l.Text)).ToArray();
        if(usable.Length==0)return loading?"正在加载歌词…":"纯音乐 敬请欣赏";
        return usable.LastOrDefault(l=>l.Seconds<=position)?.Text??"♪ "+title;
    }
    void UpdateLyric(double position)
    {
        string text=LyricAt(lyrics,position+(resource?.TimelineOffset??0),lyricsLoading,currentTrack?.Title??"");
        lyric.Text=text;desktopLyrics?.SetLyric((currentTrack?.Title??"星环音乐")+" / "+(currentTrack?.Artist??""),text);
    }
    async Task ShowLyrics()
    {
        if(Selected is not {} track)return;lyricCts?.Cancel();lyricCts?.Dispose();var cts=lyricCts=new();status.Text="读取歌词…";
        try
        {
            var lines=await sources.Lyrics(track,cts.Token);if(disposed || cts.IsCancellationRequested)return;
            using var d=new Form{Text=track.Title+" · "+track.SourceName+" 歌词",ClientSize=new(620,650),StartPosition=FormStartPosition.CenterParent,BackColor=Ui.Bg,ForeColor=Ui.Text};
            var text=new TextBox{Dock=DockStyle.Fill,Multiline=true,ReadOnly=true,ScrollBars=ScrollBars.Vertical,BackColor=Ui.Card,ForeColor=Ui.Text,Font=Ui.Font(12),BorderStyle=BorderStyle.None,Text=lines.Count==0?"暂无歌词":string.Join(Environment.NewLine,lines.Select(l=>Format(l.Seconds)+"  "+l.Text))};d.Controls.Add(text);status.Text="歌词读取完成";d.ShowDialog(FindForm());
        }
        catch(OperationCanceledException){}catch(Exception ex){if(!disposed)status.Text="歌词读取失败："+ex.Message;}
    }
    async Task ImportShare()
    {
        using var dialog=new Form{Text="导入汽水歌曲分享链接",ClientSize=new(680,160),StartPosition=FormStartPosition.CenterParent,BackColor=Ui.Bg,ForeColor=Ui.Text,Font=Ui.Font(),MaximizeBox=false,MinimizeBox=false,FormBorderStyle=FormBorderStyle.FixedDialog};
        var input=new TextBox{Left=20,Top=30,Width=640,BackColor=Ui.Card,ForeColor=Ui.Text,PlaceholderText="https://www.qishui.com/share/track?track_id=…"};var submit=Ui.Button("导入歌曲",()=>dialog.DialogResult=DialogResult.OK,true);submit.Location=new(20,90);dialog.Controls.Add(input);dialog.Controls.Add(submit);dialog.AcceptButton=submit;
        if(dialog.ShowDialog(FindForm())!=DialogResult.OK)return;status.Text="读取官方分享页…";
        searchCts?.Cancel();searchCts?.Dispose();var cts=searchCts=new();
        try{var result=await sources.ImportQishui(input.Text.Trim(),cts.Token);if(disposed || cts.IsCancellationRequested)return;AddImported([result.Track],result.Resource.Message+" · 双击播放");}catch(OperationCanceledException){}catch(Exception ex){if(!disposed)status.Text=ex.Message;}finally{if(!disposed && searchCts==cts)searchButton.Enabled=true;}
    }
    void ImportLocal()
    {
        using var d=new OpenFileDialog{Title="添加本地音乐",Multiselect=true,Filter="音频文件|*.mp3;*.flac;*.wav;*.m4a;*.aac;*.wma|所有文件|*.*"};if(d.ShowDialog(FindForm())!=DialogResult.OK)return;
        AddImported(d.FileNames.Select(f=>new MusicTrack("local",f,Path.GetFileNameWithoutExtension(f),"本地文件","",0,"",Hint:"本地音乐")),"本地音乐 · 支持格式取决于系统解码器");
    }
    void ToggleFavorite(MusicTrack? track)
    {
        if(track==null){status.Text="请点击歌曲行中的 ♡ 收藏，或先播放一首歌曲。";return;}
        var previous = library.Favorites.ToList(); bool removing=IsFavorite(track);
        library.Favorites.RemoveAll(t=>t.Key==track.Key);if(!removing)library.Favorites.Add(track);
        if(!Save()){library.Favorites=previous;UpdateFavoriteIndicators();UpdateTabs();return;}
        cache?.SyncFavorites();
        if(currentView==MusicView.Favorites)ShowView(MusicView.Favorites);else { UpdateFavoriteIndicators(); UpdateTabs(); }
        status.Text=(removing?"已取消收藏：":"已收藏：")+track.Title+" · "+track.Artist;
    }
    bool Save()
    {
        if(test)return true;
        if(store.Save(library))return true;
        status.Text=store.Error;return false;
    }
    void OpenSite()
    {
        var track=Selected??playing;if(track==null || !MusicSources.SafeMediaUrl(track.PageUrl))return;Process.Start(new ProcessStartInfo(track.PageUrl){UseShellExecute=true});
    }
    void ShowSources()
    {
        string text=string.Join("\n\n",MusicSources.Providers.Select(p=>p.Label+"："+p.Capability));MessageBox.Show(FindForm(),text+"\n\n网页内部接口可能变化。搜索结果中的原唱、翻唱、现场版分别保留；不可播放的版本不自动替换。\n接口可访问不代表获得曲库授权。","音源状态 · 2026-11-10");
    }
    static string Format(double seconds)=>TimeSpan.FromSeconds(Math.Max(0,double.IsFinite(seconds)?seconds:0)).ToString(seconds>=3600?@"hh\:mm\:ss":@"mm\:ss");
    void LoadDemo()
    {
        CacheSearchResults([new("netease","demo-ne","示例歌曲 · 界面演示","演示歌手","示例专辑",210,"",Hint:"等待检查播放权限"),new("kugou","demo-kg","示例现场版 · 界面演示","演示歌手","示例现场",245,"",Hint:"等待检查播放权限"),new("kuwo","demo-kw","示例歌曲 · 界面演示","演示歌手","示例专辑",180,"",Hint:"搜索 / 歌词可用 · 官网播放"),new("migu","demo-mi","示例歌曲 · 界面演示","演示歌手","示例专辑",215,"",Hint:"搜索 / 歌词可用 · 官网播放"),new("qishui","demo-qs","示例分享 · 界面演示","演示歌手","",214,"",Hint:"平台试听 60 秒")],"界面演示数据 · 未请求网络 · 未激活音频", "示例歌曲", 0);
    }
    protected override void Dispose(bool disposing)
    {
        if(disposing && !disposed){disposed=true;accountCts?.Cancel();accountWindow?.Dispose();accountCts?.Dispose();desktopLyrics?.Dispose();searchCts?.Cancel();playCts?.Cancel();lyricCts?.Cancel();clock.Stop();clock.Dispose();audio.Dispose();sources.Dispose();searchCts?.Dispose();playCts?.Dispose();lyricCts?.Dispose();}
        base.Dispose(disposing);
    }
}
