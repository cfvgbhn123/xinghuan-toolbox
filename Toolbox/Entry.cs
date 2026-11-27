using System.Diagnostics;
using System.Security.Principal;

namespace OrbitToolbox
{
internal static class Entry
{
    internal static string Local => Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    internal static string Folder => Path.Combine(Local,"OrbitToolbox");
    static Shell? shell;
    [STAThread] static int Main(string[] args)
    {
        // Service/worker must not initialize WinForms or create windows before selecting an input desktop.
        if(args.Contains("--kvm-secure-service"))return KvmSecureService.Run();
        if(args.Contains("--kvm-secure-worker"))return KvmSecureWorker.Run(args);
        ApplicationConfiguration.Initialize();Directory.CreateDirectory(Folder);
        if(args.Contains("--kvm-install-secure-input"))
        {
            int result=KvmSecureInstall.Install(Argument(args,"--kvm-install-secure-input")??"");
            if(result!=0)MessageBox.Show(KvmSecureInstall.Status,"KVM 后台服务");
            return result;
        }
        if(args.Contains("--kvm-remove-secure-input"))
        {
            int result=KvmSecureInstall.Remove();
            if(result!=0)MessageBox.Show(KvmSecureInstall.Status,"KVM 后台服务");
            return result;
        }
        if(args.Contains("--xiaomi-cloud-login"))return XiaomiCloudCommands.Login();
        if(args.Contains("--xiaomi-cloud-read"))return XiaomiCloudCommands.Read().GetAwaiter().GetResult();
        if(args.Contains("--xiaomi-cloud-checks"))return XiaomiCloudChecks.Run();
        if(args.Contains("--xiaomi-cloud-ui-checks"))return XiaomiCloudUiChecks.Run();
        if(args.Contains("--miio-lan-import"))return MiioLanCommands.Import();
        if(args.Contains("--miio-lan-read"))return MiioLanCommands.Read(Argument(args,"--miio-lan-read")).GetAwaiter().GetResult();
        if(args.Contains("--mi-tv-lan-checks"))return MiTvLanChecks.Run();
        if(args.Contains("--mi-tv-lan-read"))return MiioLanCommands.ReadTv(Argument(args,"--mi-tv-lan-read")).GetAwaiter().GetResult();
        if(args.Contains("--miio-lan-checks"))return MiioLanChecks.Run();
        if(args.Contains("--miio-lan-ui-checks"))return MiioLanUiChecks.Run();
        if(args.Contains("--home-client-checks"))return HomeClientChecks.Run();
        if(args.Contains("--pc-control-checks"))return PcControlChecks.Run();
        if(args.Contains("--home-ui-checks"))return HomeUiChecks.Run();
        if(args.Contains("--archive-checks"))return ArchiveChecks.Run();
        if(args.Contains("--speed-ball-checks"))return SpeedBallChecks.Run();
        if(args.Contains("--kvm-secure-client-checks"))return KvmSecureClientChecks.Run();
        if(args.Contains("--kvm-raw-mouse-checks"))return KvmRawMouseChecks.Run();
        if(args.Contains("--kvm-cycle-checks"))return KvmCycleChecks.Run();
        if(args.Contains("--kvm-shortcut-checks"))return KvmShortcutChecks.Run();
        if(args.Contains("--kvm-checks"))return KvmChecks.Run();
        if(args.Contains("--keep-awake-checks"))return KeepAwakeChecks.Run();
        if(args.Contains("--make-icon")){using var i=Ui.CreateIcon();using var f=File.Create(Path.Combine(AppContext.BaseDirectory,"Orbit.ico"));i.Save(f);return 0;}
        if(args.Contains("--register-photos")){PhotoIntegration.Register();return 0;}
        if(args.Contains("--photo-checks"))return PhotoChecks.Run();
        if(args.Contains("--music-rename-checks"))return MusicRenameChecks.Run();
        if(args.Contains("--music-account-checks"))return MusicAccountChecks.Run();
        if(args.Contains("--music-account-web-checks"))return MusicAccountChecks.Web();
        if(args.Contains("--music-cache-checks"))return MusicCacheChecks.Run();
        if(args.Contains("--desktop-lyric-checks"))return DesktopLyricChecks.Run();
        if(args.Contains("--music-playlist-checks"))return MusicPlaylistChecks.Run();
        if(args.Contains("--music-playback-mode-checks"))return MusicPlaybackModeChecks.Run();
        if(args.Contains("--music-view-checks"))return MusicViewChecks.Run();
        if(args.Contains("--music-visual-checks"))return MusicVisualChecks.Run();
        if(args.Contains("--music-checks"))return MusicChecks.Unit();
        if(args.Contains("--music-network-checks"))return MusicChecks.Network().GetAwaiter().GetResult();
        if(args.Contains("--music-ui-checks"))return MusicChecks.UiSmoke();
        if(args.Contains("--music-stream-checks"))return MusicChecks.StreamSmoke();
        if(args.Contains("--music-audio-checks"))return MusicChecks.AudioSmoke();
        if(args.Contains("--self-test"))return HubChecks.Run()==0?MusicChecks.Unit():1;
        bool smoke=args.Contains("--smoke-test");
        try
        {
            if(args.Contains("--request-install")){Process.Start(new ProcessStartInfo(Environment.ProcessPath!,"--install-admin"){UseShellExecute=true,Verb="runas",WorkingDirectory=AppContext.BaseDirectory});return 0;}
            if(args.Contains("--install")){Migration.Install();return 0;}
            if(args.Contains("--install-admin")){Migration.Install(true);return 0;}
            if(args.Contains("--replace-legacy")){Migration.StopLegacy();return 0;}
            if(args.Contains("--enable-startup")){HubStartup.Set(true);return 0;}
            if(args.Contains("--disable-startup")){HubStartup.Set(false);return 0;}
            using var instance=smoke?null:Lock("OrbitToolbox",args.Contains("--elevated")?100:1);
            string? archiveFile=Argument(args,"--archive-open")??Argument(args,"--archive-add");
            ArchiveRequest? archiveRequest=archiveFile==null?null:new(Path.GetFullPath(archiveFile),args.Contains("--archive-add"));
            string? photoFile=Argument(args,"--photo-open");
            if(photoFile!=null)photoFile=Path.GetFullPath(photoFile);
            string route=photoFile!=null?"photos":archiveRequest!=null?"archive":Argument(args,"--page")??"home";
            if(!smoke && instance==null){if(!args.Contains("--background"))SendCommand(args.Contains("--exit")?"exit":args.Contains("--snapshot")?"snapshot":args.Contains("--hide")?"hide":photoFile!=null?"photo:"+photoFile:archiveRequest!=null?"archive:"+System.Text.Json.JsonSerializer.Serialize(archiveRequest):route);return 0;}
            if(args.Contains("--exit"))return 0;
            using var sentinel=smoke?null:Lock("NetSentinel",1);using var notes=smoke?null:Lock("DailyMemo",1);
            if(!smoke && (sentinel==null||notes==null))throw new IOException("旧版哨兵或每日备忘仍在运行，请先从旧版托盘菜单退出，再打开星环工具箱。");
            Application.ThreadException+=(_,e)=>{File.AppendAllText(Path.Combine(Folder,"errors.log"),DateTime.Now+" "+e.Exception+"\n");MessageBox.Show(e.Exception.Message,"星环工具箱");};
            string dataFolder=smoke?Path.Combine(Path.GetTempPath(),"OrbitSmoke-"+Guid.NewGuid().ToString("N")):Folder;
            using var window=new Shell(args.Contains("--background"),smoke,dataFolder);shell=window;
            if(route!="home" && ValidRoute(route))window.Navigate(route);
            if(archiveRequest!=null)window.OpenArchive(archiveRequest);
            if(photoFile!=null)window.OpenPhoto(photoFile);
            Application.Run(window);shell=null;return 0;
        }
        catch(Exception ex){File.AppendAllText(Path.Combine(Folder,"errors.log"),DateTime.Now+" "+ex+"\n");if(!args.Any(a=>a.StartsWith("--install")||a=="--replace-legacy"))MessageBox.Show(ex.Message,"星环工具箱");return 1;}
    }
    internal static string? Argument(string[] args,string key){int i=Array.IndexOf(args,key);return i>=0&&i+1<args.Length?args[i+1]:null;}
    internal static bool ValidRoute(string route)=>new[]{"home","all","network","keep-awake","kvm","memo","music","archive","photos","home-control","settings","add","alerts","network-settings","memo-settings"}.Contains(route)||Catalog.Modules.Any(m=>m.Category==route);
    internal static FileStream? Lock(string name,int tries)
    {
        string folder=Path.Combine(Local,name);Directory.CreateDirectory(folder);
        for(int i=0;i<tries;i++){try{return new FileStream(Path.Combine(folder,"instance.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);}catch(IOException){if(tries>1)Thread.Sleep(100);}}
        return null;
    }
    static void SendCommand(string route)
    {
        var final=Path.Combine(Folder,"command-"+Guid.NewGuid().ToString("N")+".txt");var temp=final+".tmp";File.WriteAllText(temp,route);File.Move(temp,final);
    }
    internal static void Elevate(string arguments)
    {
        string exe=Environment.ProcessPath!;string args="--elevated "+arguments;
        if(Path.GetFileNameWithoutExtension(exe).Equals("dotnet",StringComparison.OrdinalIgnoreCase))args="\""+Environment.GetCommandLineArgs()[0]+"\" "+args;
        try {Process.Start(new ProcessStartInfo(exe,args){UseShellExecute=true,Verb="runas",WorkingDirectory=AppContext.BaseDirectory});shell?.Exit();}
        catch(System.ComponentModel.Win32Exception ex){if(ex.NativeErrorCode!=1223)MessageBox.Show(ex.Message,"管理员模式");}
    }
}
}
namespace NetSentinel
{
    internal static class Program
    {
        public const string AppVersion="1.2.0 / ORBIT 1.1";
        public static bool IsAdmin=>new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);
        public static void Elevate()=>OrbitToolbox.Entry.Elevate("--page network");
    }
    internal static class Startup
    {
        public static bool Enabled()=>OrbitToolbox.HubStartup.Enabled;
        public static void Set(bool enabled)=>OrbitToolbox.HubStartup.Set(enabled);
    }
}
