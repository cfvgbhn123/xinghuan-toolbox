using System.Diagnostics;
using NetSentinel;
namespace OrbitToolbox;

internal sealed class Shell : Form
{
    readonly NotifyIcon tray;
    readonly Dashboard network;
    readonly MemoService memo;
    readonly Catalog catalog;
    readonly KeepAwake keepAwake = new();
    readonly KvmService kvm;
    readonly Panel host=new(){Dock=DockStyle.Fill,BackColor=Ui.Bg};
    readonly Label pageTitle=Ui.Label("控制台总览",17,null,true), footer=Ui.Label("",9,Ui.Muted);
    readonly TextBox search=new(){PlaceholderText="搜索工具 / 分类",Width=210,BackColor=Ui.Card,ForeColor=Ui.Text,BorderStyle=BorderStyle.FixedSingle};
    readonly System.Windows.Forms.Timer timer=new(){Interval=1000};
    readonly List<SidebarButton> nav=[];
    readonly List<FlowLayoutPanel> tileFlows=[];
    readonly bool startHidden, test;
    readonly string folder;
    bool opened, exit, disposed;
    string current="home", notificationRoute="home";
    Control? page;
    MemoPage? memoPage;
    MusicPage? musicPage;
    ArchivePage? archivePage;
    PhotoPage? photoPage;
    HomeControlPage? homeControlPage;
    readonly MusicCacheService? musicCache;
    Panel? networkPage;
    SpeedBall? speedBall;
    Label? homeDown,homeUp,homeTasks,homeNext;
    int testStage, statusTicks;
    public int ResidentTicks=>memo.TickCount;
    public int OnDemandLaunches=>catalog.LaunchCount+(musicPage==null?0:1)+(archivePage==null?0:1)+(photoPage==null?0:1)+(homeControlPage==null?0:1);
    public Shell(bool hidden,bool smoke,string folder)
    {
        startHidden=hidden;test=smoke;this.folder=folder;catalog=new Catalog(folder);
        Text="星环工具箱 · ORBIT";Font=Ui.Font();BackColor=Ui.Bg;ForeColor=Ui.Text;Icon=Ui.CreateIcon();DoubleBuffered=true;
        AutoScaleMode=AutoScaleMode.Dpi;ClientSize=new(1460,900);MinimumSize=new(1120,720);StartPosition=FormStartPosition.CenterScreen;
        var area=Screen.PrimaryScreen!.WorkingArea;Size=new(Math.Min(Width,area.Width-50),Math.Min(Height,area.Height-50));
        tray=new NotifyIcon{Icon=Icon,Text="星环工具箱 · 后台守护已启动",Visible=!test};
        tray.DoubleClick+=(_,_)=>Navigate("home");tray.BalloonTipClicked+=(_,_)=>Navigate(notificationRoute);
        network=new Dashboard(test,false,true);network.HomeRequested+=()=>Navigate("home");network.Notification+=(title,body)=>Notify("network",title,body);
        memo=new MemoService(test?Path.Combine(folder,"memo"):null,test);memo.Notification+=(title,body)=>Notify("memo",title,body);memo.OpenRequested+=()=>Navigate("memo");
        if(!test)musicCache=new MusicCacheService(folder);
        kvm=new KvmService(folder,!test);
        kvm.Notice+=(title,detail,remote)=>{if(!test)KvmToast.ShowNotice(title,detail,remote);};
        BuildLayout();BuildTray();
        Guard(()=>keepAwake.SetEnabled(catalog.Config.KeepAwakeEnabled));
        ShowPage("home");network.StartModule();
        timer.Tick+=(_,_)=>Tick();timer.Start();
        FormClosing+=(_,e)=>{if(!exit && e.CloseReason==CloseReason.UserClosing){e.Cancel=true;Hide();}else Shutdown();};
        Resize+=(_,_)=>{if(WindowState==FormWindowState.Minimized)Hide();};
    }
    protected override void SetVisibleCore(bool value)=>base.SetVisibleCore(value && (!startHidden || opened));
    protected override void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        if(catalog!=null && network!=null && !disposed)SyncSpeedBall();
    }
    void SyncSpeedBall(bool explicitlyShow=false)
    {
        if(disposed || !catalog.Config.SpeedBallEnabled){speedBall?.Hide();return;}
        if(Visible && !explicitlyShow){speedBall?.Hide();return;}
        if(speedBall==null)
        {
            var config=catalog.Config;
            Point? saved=config.SpeedBallX is {} x && config.SpeedBallY is {} y?new Point(x,y):null;
            speedBall=new SpeedBall(saved);
            speedBall.OpenRequested+=()=>Navigate("home");
            speedBall.Dismissed+=()=>Guard(()=>SetSpeedBallEnabled(false));
            speedBall.PositionChanged+=point=>Guard(()=>
            {
                config.SpeedBallX=point.X;config.SpeedBallY=point.Y;catalog.Save();
            });
        }
        speedBall.SetRates(network.UploadRate,network.DownloadRate);
        if(!speedBall.Visible)speedBall.Show();
    }
    void SetSpeedBallEnabled(bool enabled)
    {
        bool previous=catalog.Config.SpeedBallEnabled;
        catalog.Config.SpeedBallEnabled=enabled;
        try{catalog.Save();}catch{catalog.Config.SpeedBallEnabled=previous;SyncSpeedBall();throw;}
        SyncSpeedBall(enabled);
        if(current=="settings")ShowPage("settings");
    }
    void BuildLayout()
    {
        var sidebar=new Panel{Dock=DockStyle.Left,Width=234,BackColor=Ui.Side,Padding=new(16,16,16,16)};
        var brand=new SidebarBrand{Dock=DockStyle.Top,Height=96};
        var links=new FlowLayoutPanel{Dock=DockStyle.Fill,FlowDirection=FlowDirection.TopDown,WrapContents=false,AutoScroll=true};
        SidebarButton Nav(string id,string text,string icon,Color accent,bool primary=false)
        {
            var b=new SidebarButton(text,icon,accent,primary){Tag=id,Size=new(202,46),Margin=new(0,0,0,6)};
            b.Click+=(_,_)=>Navigate(id);nav.Add(b);return b;
        }
        void Group(string title,string detail)
        {
            var label=Ui.Label(title+"   /   "+detail,7,Ui.Muted);label.Size=new(196,34);label.Margin=new(6,8,0,4);links.Controls.Add(label);
        }
        Group("工作空间","WORKSPACE");
        links.Controls.Add(Nav("home","控制台总览","home",Ui.Cyan,true));
        links.Controls.Add(Nav("all","全部工具","grid",Ui.Cyan,true));
        Group("工具分类","COLLECTIONS");
        foreach(var m in Catalog.Modules.DistinctBy(m=>m.Category))links.Controls.Add(Nav(m.Category,m.Category,m.Id,m.Accent));
        var bottom=new Panel{Dock=DockStyle.Bottom,Height=136,Padding=new(0,12,0,0)};
        var settings=Nav("settings","助手设置","settings",Ui.Cyan);settings.Dock=DockStyle.Top;bottom.Controls.Add(settings);
        bottom.Controls.Add(new SidebarStatus{Dock=DockStyle.Bottom,Height=66});
        sidebar.Controls.Add(links);sidebar.Controls.Add(brand);sidebar.Controls.Add(bottom);
        var main=new Panel{Dock=DockStyle.Fill};
        var header=new Panel{Dock=DockStyle.Top,Height=76,Padding=new(26,16,20,12),BackColor=Ui.Side};
        pageTitle.Dock=DockStyle.Fill;header.Controls.Add(pageTitle);
        var right=new FlowLayoutPanel{Dock=DockStyle.Right,Width=400,FlowDirection=FlowDirection.LeftToRight,Padding=new(0,6,0,0)};
        search.Margin=new(0,4,16,0);right.Controls.Add(search);right.Controls.Add(Ui.Button("隐藏到托盘",Hide));header.Controls.Add(right);
        search.KeyDown+=(_,e)=>{if(e.KeyCode==Keys.Enter){Navigate("all");e.SuppressKeyPress=true;}};
        search.TextChanged+=(_,_)=>{if(current=="all")ShowPage("all");};
        footer.Dock=DockStyle.Bottom;footer.Height=32;footer.Padding=new(26,0,10,0);main.Controls.Add(host);main.Controls.Add(header);main.Controls.Add(footer);
        Controls.Add(main);Controls.Add(sidebar);
    }
    public void Navigate(string route)
    {
        speedBall?.Hide();
        opened=true;Show();WindowState=FormWindowState.Normal;Activate();
        if(route=="add"){ShowPage("memo");memo.Edit(this,null);return;}
        if(route=="alerts"){ShowPage("network");network.ShowAlerts();return;}
        if(route=="network-settings"){ShowPage("network");network.OpenSettings();return;}
        if(route=="memo-settings"){ShowPage("memo");memo.Settings(this);return;}
        ShowPage(route);
    }
    void ShowPage(string id)
    {
        current=id;host.SuspendLayout();musicPage?.Hide();host.Controls.Clear();
        if(page!=null && page!=memoPage && page!=networkPage && page!=musicPage && page!=archivePage && page!=photoPage && page!=homeControlPage)page.Dispose();
        tileFlows.Clear();homeDown=homeUp=homeTasks=homeNext=null;
        if(id=="network")
        {
            pageTitle.Text="系统与网络  /  流量哨兵";
            if(networkPage==null)
            {
                networkPage=new Panel{Dock=DockStyle.Fill,AutoScroll=true};networkPage.Controls.Add(network);network.Location=Point.Empty;network.Show();
                networkPage.Resize+=(_,_)=>network.Size=new(Math.Max(1230,networkPage.ClientSize.Width-20),Math.Max(800,networkPage.ClientSize.Height-20));
            }
            page=networkPage;
        }
        else if(id=="memo"){pageTitle.Text="效率与提醒  /  事项提醒";page=memoPage??=new MemoPage(memo);}
        else if(id=="music")
        {
            pageTitle.Text="音乐与音频  /  星环音乐";
            if(musicPage==null){musicPage=new MusicPage(folder,test,musicCache);musicPage.ShowMusicRequested+=()=>Navigate("music");musicPage.ReleaseRequested+=()=>{var old=musicPage;musicPage=null;ShowPage("home");old?.Dispose();};}
            page=musicPage;
        }
        else if(id=="kvm"){pageTitle.Text="系统与网络  /  KVM 群控设置";page=new KvmPage(kvm);}
        else if(id=="keep-awake"){pageTitle.Text="系统与网络  /  防电脑休眠";page=new KeepAwakePage(keepAwake,enabled=>Guard(()=>SetKeepAwakeEnabled(enabled)));}
        else if(id=="settings"){pageTitle.Text="助手设置";page=SettingsPage();}
        else if(id=="archive"){pageTitle.Text="文件工具  /  压缩与解压";page=archivePage??=new ArchivePage();}
        else if(id=="home-control"){pageTitle.Text="家居与设备  /  家电控制台";page=homeControlPage??=new HomeControlPage(folder,()=>Navigate("home"));}
        else if(id=="photos"){pageTitle.Text="图片与设计  /  星环看图";page=photoPage??=new PhotoPage(Path.Combine(folder,"photos"));}
        else if(id=="home"){pageTitle.Text="控制台总览";page=HomePage();}
        else {pageTitle.Text=id=="all"?"全部工具":id;page=ToolsPage(id);}
        page.Dock=DockStyle.Fill;host.Controls.Add(page);page.Show();host.ResumeLayout();
        var category=Catalog.Modules.FirstOrDefault(m=>m.Id==id)?.Category;
        foreach(var b in nav)b.Selected=(string)b.Tag! == id || (string)b.Tag! == category;
        ResizeTiles();UpdateStatus();
    }
    Panel ScrollPage()=>new(){Dock=DockStyle.Fill,AutoScroll=true,Padding=new(26,22,26,22),BackColor=Ui.Bg};
    FlowLayoutPanel Vertical()=>new(){Dock=DockStyle.Top,AutoSize=true,FlowDirection=FlowDirection.TopDown,WrapContents=false};
    Label Section(string title,string subtitle)
    {
        var l=Ui.Label(title+"     "+subtitle,11,Ui.Text,true);l.Height=50;l.Margin=new(0,4,0,6);return l;
    }
    FlowLayoutPanel Tiles()
    {
        var f=new FlowLayoutPanel{AutoSize=false,WrapContents=true,Margin=new(0),Padding=new(0)};tileFlows.Add(f);return f;
    }
    Control HomePage()
    {
        var p=ScrollPage();var v=Vertical();p.Controls.Add(v);var hero=new Hero{Margin=new(0,0,0,18)};v.Controls.Add(hero);
        var metrics=new TableLayoutPanel{Height=91,ColumnCount=3,Margin=new(0,0,0,5)};
        homeDown=Ui.Label("",16,Ui.Cyan,true);homeUp=Ui.Label("",16,Ui.Blue,true);homeTasks=Ui.Label("",16,Ui.Green,true);
        foreach(var l in new[]{homeDown,homeUp,homeTasks}){metrics.ColumnStyles.Add(new(SizeType.Percent,33.33f));l.Dock=DockStyle.Fill;l.BackColor=Ui.Card;l.Padding=new(18,0,8,0);l.Margin=new(0,0,14,0);metrics.Controls.Add(l);}v.Controls.Add(metrics);
        homeNext=Ui.Label("",9,Ui.Muted);homeNext.Height=32;v.Controls.Add(homeNext);
        v.Controls.Add(Section("常用工具","右键卡片管理固定位置"));var favorites=Tiles();v.Controls.Add(favorites);
        for(int i=0;i<6;i++)
        {
            int slot=i;string? id=catalog.Config.Favorites[i];ModuleTile tile;
            if(id==null)tile=new ModuleTile("添加常用工具","为下一件趁手的工具留个位置","预留空槽 0"+(i+1),"＋",Ui.Muted,()=>ChooseFavorite(slot));
            else {tile=ToolTile(Catalog.Get(id));var menu=new ContextMenuStrip();menu.Items.Add("更换此位置",null,(_,_)=>ChooseFavorite(slot));menu.Items.Add("从常用移除",null,(_,_)=>Guard(()=>{catalog.Config.Favorites[slot]=null;catalog.Save();ShowPage("home");BuildTray();}));tile.ContextMenuStrip=menu;tile.Disposed+=(_,_)=>menu.Dispose();}
            favorites.Controls.Add(tile);
        }
        v.Controls.Add(Section("后台守护","关闭面板后，服务持续工作"));
        var info=Ui.Label("◈  流量哨兵     实时采样与超限预警           ✓  事项提醒     每日事项与定时通知",10,Ui.Muted);info.Height=42;v.Controls.Add(info);
        var line=Ui.Label("已内置星环音乐、压缩与解压、星环看图、家电控制台；更多工具可按需接入。",9,Ui.Muted);line.Height=36;v.Controls.Add(line);
        p.SizeChanged+=(_,_)=>{int w=Math.Max(600,p.ClientSize.Width-68);v.Width=w;hero.Width=w;metrics.Width=w;foreach(Control c in v.Controls)if(c is Label)c.Width=w;ResizeTiles();};return p;
    }
    Control ToolsPage(string category)
    {
        var p=ScrollPage();var v=Vertical();p.Controls.Add(v);
        string query=search.Text.Trim();var modules=Catalog.Modules.Where(m=>(category=="all" || m.Category==category) && (m.Name+m.Category+m.Subtitle).Contains(query,StringComparison.OrdinalIgnoreCase)).ToArray();
        foreach(var mode in new[]{ActivationMode.Resident,ActivationMode.OnDemand})
        {
            var selected=modules.Where(m=>m.Mode==mode).ToArray();if(selected.Length==0)continue;
            v.Controls.Add(Section(mode==ActivationMode.Resident?"后台服务":"按需工具",mode==ActivationMode.Resident?"随助手启动 · 持续运行":"点击才激活 · 未接入的分类保留为空槽"));
            var flow=Tiles();foreach(var m in selected)flow.Controls.Add(ToolTile(m));v.Controls.Add(flow);
        }
        if(modules.Length==0){var empty=Ui.Label("没有匹配的工具。清空顶部搜索后再试。",12,Ui.Muted);empty.Size=new(600,80);v.Controls.Add(empty);}
        p.SizeChanged+=(_,_)=>{v.Width=Math.Max(600,p.ClientSize.Width-68);foreach(Control c in v.Controls)if(c is Label)c.Width=v.Width;ResizeTiles();};return p;
    }
    ModuleTile ToolTile(ModuleInfo m)
    {
        string state=m.Id=="home-control"?(homeControlPage==null?"按需加载 · 家电控制":"已加载 · 打开控制台"):m.Id=="archive"?(archivePage==null?"按需加载 · 内置":"已激活 · 内置"):m.Id=="music"?(musicPage==null?"按需加载 · 内置":"已激活 · 内置"):m.Id=="photos"?(photoPage==null?"按需加载 · 内置":"已激活 · 内置"):m.Mode==ActivationMode.Resident?"● 后台运行":catalog.IsRunning(m.Id)?"已启动 · 按需工具":catalog.Connected(m.Id)?"按需启动":"按需工具 · 待接入";
        if(m.Id=="kvm")state=kvm.Settings.Enabled?(kvm.RemoteActive?(kvm.Settings.Role==KvmRole.Master?$"● 正在控制子端 {kvm.CurrentDeviceIndex}":"● 子端受控中"):kvm.Settings.Role==KvmRole.Slave?"● 子端等待 / 已连接":"● 主端已启用 · 753 切换"):"○ 已关闭 · 点击设置";
        if(m.Id=="keep-awake")state=keepAwake.Enabled?"● 已开启 · 防止自动待机":"○ 已关闭 · 点击设置";
        var tile=new ModuleTile(m.Name,m.Subtitle,state,m.Glyph,m.Accent,()=>OpenModule(m));
        if(m.Mode==ActivationMode.OnDemand && m.Id!="music" && m.Id!="archive" && m.Id!="photos" && m.Id!="home-control")
        {
            var menu=new ContextMenuStrip();menu.Items.Add("选择 / 更换 EXE 程序",null,(_,_)=>Connect(m));
            if(catalog.Config.Executables.ContainsKey(m.Id))menu.Items.Add("移除此工具的接入",null,(_,_)=>Guard(()=>{catalog.Config.Executables.Remove(m.Id);catalog.Save();ShowPage(current);}));
            tile.ContextMenuStrip=menu;tile.Disposed+=(_,_)=>menu.Dispose();
        }
        return tile;
    }
    void ResizeTiles()
    {
        int available=Math.Max(600,host.ClientSize.Width-68);int columns=available>=860?3:2;
        foreach(var f in tileFlows){f.Width=available;f.Height=(int)Math.Ceiling(f.Controls.Count/(double)columns)*164;foreach(Control c in f.Controls)c.Width=available/columns-18;}
    }
    void OpenModule(ModuleInfo m)
    {
        if(m.Mode==ActivationMode.Resident || m.Id=="music" || m.Id=="archive" || m.Id=="photos" || m.Id=="home-control"){Navigate(m.Id);return;}
        if(!catalog.Connected(m.Id)){Connect(m);return;}
        Guard(()=>{catalog.Launch(m.Id);ShowPage(current);});
    }
    void Connect(ModuleInfo m)
    {
        using var d=new OpenFileDialog{Title="接入"+m.Name+" · 选择 EXE，之后点击卡片启动",Filter="Windows 程序|*.exe",CheckFileExists=true};
        if(d.ShowDialog(this)!=DialogResult.OK)return;Guard(()=>{catalog.Connect(m.Id,d.FileName);ShowPage(current);BuildTray();});
    }
    void ChooseFavorite(int slot)
    {
        using var d=new Form{Text="选择常用工具 · 位置 "+(slot+1),ClientSize=new(440,480),StartPosition=FormStartPosition.CenterParent,BackColor=Ui.Bg,ForeColor=Ui.Text,Font=Ui.Font(),FormBorderStyle=FormBorderStyle.FixedDialog,MaximizeBox=false,MinimizeBox=false};
        var list=new FlowLayoutPanel{Dock=DockStyle.Fill,Padding=new(22),FlowDirection=FlowDirection.TopDown,WrapContents=false,AutoScroll=true};
        foreach(var m in Catalog.Modules){var b=Ui.Button(m.Name+"   /   "+m.Category,()=>Guard(()=>{catalog.Config.Favorites[slot]=m.Id;catalog.Save();d.DialogResult=DialogResult.OK;}));b.Size=new(390,52);b.Margin=new(0,0,0,12);list.Controls.Add(b);}d.Controls.Add(list);
        if(d.ShowDialog(this)==DialogResult.OK){ShowPage("home");BuildTray();}
    }
    Control SettingsPage()
    {
        var p=ScrollPage();var v=Vertical();p.Controls.Add(v);
        void TextLine(string text,int height=52){var l=Ui.Label(text,11,Ui.Muted);l.Size=new(850,height);v.Controls.Add(l);}
        v.Controls.Add(Section("启动与常驻","一个程序 · 一个托盘入口"));
        TextLine("登录启动："+(HubStartup.Enabled?"已开启":"未开启")+"    |    当前权限："+(NetSentinel.Program.IsAdmin?"管理员，可采集进程流量":"普通用户，网卡监测与事项提醒可用"));
        var row=new FlowLayoutPanel{Width=870,Height=54};row.Controls.Add(Ui.Button(HubStartup.Enabled?"关闭登录启动":"开启登录启动",()=>Guard(()=>{HubStartup.Set(!HubStartup.Enabled);ShowPage("settings");})));row.Controls.Add(Ui.Button("管理员模式",()=>Entry.Elevate("--page network")));v.Controls.Add(row);
        TextLine("后台服务：流量哨兵、事项提醒。隐藏 / 关闭面板后继续运行。\n按需工具：只在点击时启动；浏览分类、固定到常用位置不会激活工具。",80);
        v.Controls.Add(Section("网速悬浮球","GDI 图案 · 实时上传 / 下载"));
        TextLine("关闭、最小化或隐藏主面板时自动显示。拖动可移动，右键可关闭。\n图案不透明度 0.15，绿色网速每秒更新；开关状态与位置自动保存。",70);
        var speed=Ui.Button(catalog.Config.SpeedBallEnabled?"关闭网速悬浮球":"开启网速悬浮球",()=>Guard(()=>SetSpeedBallEnabled(!catalog.Config.SpeedBallEnabled)));speed.Width=200;v.Controls.Add(speed);
        v.Controls.Add(Section("数据与扩展","保留已有使用记录"));
        TextLine("哨兵的历史统计、预警设置，以及提醒事项与完成记录沿用本机现有数据。\n常用位置与工具路径保存在星环工具箱自己的配置中。",80);
        var folders=new FlowLayoutPanel{Width=870,Height=54};folders.Controls.Add(Ui.Button("工具箱配置",()=>OpenFolder(folder)));folders.Controls.Add(Ui.Button("哨兵数据",()=>OpenFolder(Path.Combine(Entry.Local,"NetSentinel"))));folders.Controls.Add(Ui.Button("提醒数据",()=>OpenFolder(Path.Combine(Entry.Local,"DailyMemo"))));v.Controls.Add(folders);
        TextLine("预留工具可接入 EXE 作为按需工具。\n已内置星环音乐与 7-Zip / Brotli 压缩解压；预留聊天通讯、影音播放。",80);
        var quit=Ui.Button("退出整个助手",Exit);quit.Width=160;v.Controls.Add(quit);
        return p;
    }
    void BuildTray()
    {
        var menu=new ContextMenuStrip{Font=Ui.Font(9)};
        menu.Items.Add("星环工具箱 · 打开控制台",null,(_,_)=>Navigate("home"));menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("流量哨兵",null,(_,_)=>Navigate("network"));menu.Items.Add("事项提醒",null,(_,_)=>Navigate("memo"));menu.Items.Add("星环音乐",null,(_,_)=>Navigate("music"));menu.Items.Add("收藏离线缓存",null,(_,_)=>{Navigate("music");musicCache?.ShowWindow(this);});menu.Items.Add("＋ 新增事项",null,(_,_)=>Navigate("add"));
        menu.Items.Add("KVM 群控设置",null,(_,_)=>Navigate("kvm"));
        menu.Items.Add("KVM 立即恢复本机 / 结束受控",null,(_,_)=>kvm.ReturnLocal());
        menu.Items.Add("防电脑休眠",null,(_,_)=>Navigate("keep-awake"));
        menu.Items.Add("流量预警记录",null,(_,_)=>Navigate("alerts"));menu.Items.Add("预警设置",null,(_,_)=>Navigate("network-settings"));menu.Items.Add("提醒设置",null,(_,_)=>Navigate("memo-settings"));
        menu.Items.Add("压缩与解压",null,(_,_)=>Navigate("archive"));menu.Items.Add("星环看图",null,(_,_)=>Navigate("photos"));menu.Items.Add("家电控制台",null,(_,_)=>Navigate("home-control"));
        var custom=catalog.Config.Favorites.Where(id=>id!=null).Distinct().Select(id=>Catalog.Get(id!)).Where(m=>m.Mode==ActivationMode.OnDemand && catalog.Connected(m.Id)).ToArray();
        if(custom.Length>0){menu.Items.Add(new ToolStripSeparator());foreach(var m in custom)menu.Items.Add(m.Name,null,(_,_)=>OpenModule(m));}
        menu.Items.Add(new ToolStripSeparator());menu.Items.Add("全部工具",null,(_,_)=>Navigate("all"));menu.Items.Add("助手设置",null,(_,_)=>Navigate("settings"));menu.Items.Add("退出助手（停止后台服务）",null,(_,_)=>Exit());
        var old=tray.ContextMenuStrip;tray.ContextMenuStrip=menu;old?.Dispose();
    }
    void Notify(string route,string title,string body){notificationRoute=route;if(!test)tray.ShowBalloonTip(6000,"星环工具箱 · "+title,body[..Math.Min(240,body.Length)],ToolTipIcon.Info);}
    void UpdateStatus()
    {
        if(homeDown!=null){homeDown.Text="↓  "+Units.Rate(network.DownloadRate);homeUp!.Text="↑  "+Units.Rate(network.UploadRate);homeTasks!.Text=$"今日事项   {memo.Done} / {memo.Total}";homeNext!.Text=memo.Next is {} t?$"◷  今日提醒  {t.TimeText}  {t.Title}":"✓  今日定时事项已处理";}
        footer.Text="● 后台服务运行中   ·   "+network.CollectorStatus+"   |   "+DateTime.Now.ToString("HH:mm:ss");
        if(!test){var tip=$"星环工具箱 ↓{Units.Rate(network.DownloadRate)} ↑{Units.Rate(network.UploadRate)} · 待办 {memo.Total-memo.Done}";tray.Text=tip[..Math.Min(63,tip.Length)];}
    }
    void Tick()
    {
        if(!Visible && catalog.Config.SpeedBallEnabled && speedBall==null)SyncSpeedBall();
        if(speedBall?.Visible==true)speedBall.SetRates(network.UploadRate,network.DownloadRate);
        if(Visible)UpdateStatus();
        if(!test && ++statusTicks % 5 == 0)
        {
            var statusFile=Path.Combine(folder,"runtime.json");
            File.WriteAllText(statusFile+".tmp", System.Text.Json.JsonSerializer.Serialize(new { Pid=Environment.ProcessId, Page=current, Visible, KeepAwakeEnabled=keepAwake.Enabled, KvmEnabled=kvm.Settings.Enabled, KvmRole=kvm.Settings.Role.ToString(), KvmConnected=kvm.Connected, KvmRemoteActive=kvm.RemoteActive, KvmCurrentDevice=kvm.CurrentDeviceIndex, KvmConnectedCount=kvm.ConnectedCount, KvmMouseStatistics=kvm.MouseStatistics, KvmNetworkPriority=kvm.NetworkPriorityStatus, KvmSecureInput=kvm.SecureInputStatus, NetworkSamples=network.SamplingTicks, ReminderTicks=memo.TickCount, OnDemandLaunches=catalog.LaunchCount, NetworkStatus=network.CollectorStatus, Updated=DateTime.Now }));
            File.Move(statusFile+".tmp",statusFile,true);
        }
        if(test){SmokeTick();return;}
        foreach(var f in Directory.GetFiles(folder,"command-*.txt").Take(20))
        {
            try {string route=File.ReadAllText(f).Trim();File.Delete(f);if(route=="exit"){Exit();return;}if(route=="snapshot"){CapturePreview("live");continue;}if(route=="hide"){Hide();continue;}if(route.StartsWith("archive:")){var request=System.Text.Json.JsonSerializer.Deserialize<ArchiveRequest>(route[8..]);if(request!=null)OpenArchive(request);continue;}if(route.StartsWith("photo:")){OpenPhoto(route[6..]);continue;}if(Entry.ValidRoute(route))Navigate(route);}catch(IOException){}catch(System.Text.Json.JsonException){}
        }
    }
    void SmokeTick()
    {
        testStage++;
        if(testStage==2)CapturePreview("overview");
        if(testStage==3)Navigate("all");if(testStage==4)CapturePreview("tools");
        if(testStage==5)((ToolStripMenuItem)tray.ContextMenuStrip!.Items.Cast<ToolStripItem>().First(i=>i.Text=="事项提醒")).PerformClick();if(testStage==6)CapturePreview("reminders");
        if(testStage==7)((ToolStripMenuItem)tray.ContextMenuStrip!.Items.Cast<ToolStripItem>().First(i=>i.Text=="流量哨兵")).PerformClick();if(testStage==8)CapturePreview("network");
        if(testStage==9)Hide();
        if(testStage==11){if(ResidentTicks<9 || OnDemandLaunches!=0 || network.TopLevel || network.SamplingTicks<9)throw new Exception("后台生命周期验证失败");File.WriteAllText(Path.Combine(AppContext.BaseDirectory,"integration-checks.txt"),$"Resident reminder ticks: {ResidentTicks}\nResident network samples: {network.SamplingTicks}\nOn-demand launches: {OnDemandLaunches}\nEmbedded network is top-level: {network.TopLevel}\nShell tray visible during test: {tray.Visible}\n");exit=true;Close();}
    }
    void CapturePreview(string name){Update();using var bmp=new Bitmap(Width,Height);DrawToBitmap(bmp,new Rectangle(Point.Empty,Size));bmp.Save(Path.Combine(AppContext.BaseDirectory,name+"-preview.png"));}
    static void OpenFolder(string p){Directory.CreateDirectory(p);Process.Start(new ProcessStartInfo("explorer.exe",p){UseShellExecute=true});}
    void Guard(Action action){try{action();}catch(Exception ex){MessageBox.Show(this,ex.Message,"星环工具箱",MessageBoxButtons.OK,MessageBoxIcon.Warning);}}
    public void Exit(){if(photoPage?.CanClose()==false)return;exit=true;Close();}
    internal void OpenArchive(ArchiveRequest request)
    {
        if(!Path.IsPathFullyQualified(request.File) || (!File.Exists(request.File) && !Directory.Exists(request.File)))return;
        Navigate("archive");if(request.Create)archivePage!.AddSources([request.File]);else _=archivePage!.OpenAsync(request.File);
    }
    internal void OpenPhoto(string file)
    {
        if(!File.Exists(file))return;
        Navigate("photos");photoPage!.OpenImage(file);
    }
    void SetKeepAwakeEnabled(bool enabled)
    {
        bool previous=keepAwake.Enabled;
        keepAwake.SetEnabled(enabled);
        catalog.Config.KeepAwakeEnabled=enabled;
        try{catalog.Save();}
        catch{catalog.Config.KeepAwakeEnabled=previous;keepAwake.SetEnabled(previous);throw;}
    }
    void Shutdown(){if(disposed)return;disposed=true;timer.Stop();try{kvm.Dispose();KvmToast.CloseAll();keepAwake.Dispose();}finally{speedBall?.Dispose();homeControlPage?.Dispose();archivePage?.Dispose();photoPage?.Dispose();musicCache?.Dispose();musicPage?.Dispose();memo.Dispose();network.Dispose();tray.Visible=false;tray.ContextMenuStrip?.Dispose();tray.Dispose();}}
    protected override void Dispose(bool disposing){if(disposing){Shutdown();timer.Dispose();Icon?.Dispose();}base.Dispose(disposing);}
}
